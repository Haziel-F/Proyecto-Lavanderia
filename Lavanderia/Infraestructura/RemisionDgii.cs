using Lavanderia.Dominio;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Lavanderia.Infraestructura;

internal sealed class RemisionDgii(ConfiguracionFiscal configuracion) : IRemisionFiscal
{
    private static readonly HttpClient Cliente = new(new HttpClientHandler { AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly ConcurrentDictionary<(AmbienteFiscal, string, string), (string Valor, DateTimeOffset Expira)>
        Tokens = new();

    private string Ruta => XmlFiscal.RutaAmbiente(configuracion.Ambiente);
    private string Ecf => $"https://ecf.dgii.gov.do/{Ruta}";
    private string Fc => $"https://fc.dgii.gov.do/{Ruta}";

    public async Task<ResultadoFiscal> EnviarAsync(FacturaElectronica factura, CancellationToken cancelacion)
    {
        bool resumen = factura.Datos.UsaResumen;
        string url = resumen ? $"{Fc}/recepcionfc/api/recepcion/ecf" : $"{Ecf}/recepcion/api/facturaselectronicas";
        string xml = resumen ? factura.ResumenFirmado ?? throw new InvalidOperationException("Falta el resumen firmado.") : factura.XmlFirmado;
        using var contenido = ArchivoXml(xml, factura.Datos.Rnc + factura.Datos.EncF + ".xml");
        var respuesta = await PeticionAsync(HttpMethod.Post, url, contenido, await TokenAsync(cancelacion), cancelacion);
        if (resumen) return Interpretar(respuesta);
        using var json = JsonDocument.Parse(respuesta);
        var track = Texto(json.RootElement, "trackId");
        if (!string.IsNullOrWhiteSpace(track))
            return new(EstadoFiscal.EnProceso, "Recibida por la DGII. Consulta el resultado de validación.", respuesta, track);
        return Interpretar(respuesta);
    }

    public async Task<ResultadoFiscal> ConsultarAsync(FacturaElectronica factura, CancellationToken cancelacion)
    {
        var datos = factura.Datos;
        if (datos.UsaResumen)
        {
            var tokenResumen = await TokenAsync(cancelacion);
            var url = $"{Fc}/consultarfce/api/Consultas/Consulta?RNC_Emisor={datos.Rnc}&ENCF={datos.EncF}" +
                $"&Cod_Seguridad_eCF={Uri.EscapeDataString(factura.CodigoSeguridad)}";
            return Interpretar(await PeticionAsync(HttpMethod.Get, url, null, tokenResumen, cancelacion));
        }
        if (!string.IsNullOrEmpty(factura.TrackId))
            return await ConsultarTrackAsync(factura, factura.TrackId, false, cancelacion);
        // La consulta por e-NCF está documentada para pre-certificación. En certificación
        // se necesita recuperar el TrackId en el portal si se perdió antes de guardarlo.
        if (configuracion.Ambiente == AmbienteFiscal.Certificacion)
            return new(EstadoFiscal.SinConfirmar, "Recupera el TrackId en el Portal de Certificación antes de reintentar.");
        var token = await TokenAsync(cancelacion);
        var consulta = $"{Ecf}/consultatrackids/api/trackids/consulta?rncemisor={datos.Rnc}&encf={datos.EncF}";
        string respuesta = await PeticionAsync(HttpMethod.Get, consulta, null, token, cancelacion);
        using var json = JsonDocument.Parse(respuesta);
        if (json.RootElement.ValueKind == JsonValueKind.Array)
        {
            var entradas = json.RootElement.EnumerateArray().ToArray();
            if (entradas.Length == 0) return new(EstadoFiscal.NoEncontrada, "La DGII no encontró el e-NCF.", respuesta);
            var entrada = entradas.OrderByDescending(e => Texto(e, "fechaRecepcion"), StringComparer.Ordinal).First();
            return Interpretar(entrada.GetRawText());
        }
        return Interpretar(respuesta);
    }

    internal async Task<ResultadoFiscal> ConsultarTrackAsync(FacturaElectronica factura, string trackId, bool validarTitular,
        CancellationToken cancelacion)
    {
        var url = $"{Ecf}/consultaresultado/api/consultas/estado?trackid={Uri.EscapeDataString(trackId)}";
        var respuesta = await PeticionAsync(HttpMethod.Get, url, null, await TokenAsync(cancelacion), cancelacion);
        var resultado = Interpretar(respuesta);
        if (validarTitular)
        {
            using var json = JsonDocument.Parse(respuesta);
            if (!string.Equals(Texto(json.RootElement, "eNCF"), factura.Datos.EncF, StringComparison.OrdinalIgnoreCase) ||
                Texto(json.RootElement, "rnc") != factura.Datos.Rnc)
                throw new InvalidOperationException("La DGII no confirmó que el TrackId corresponde a esta factura.");
        }
        return resultado.Estado == EstadoFiscal.NoEncontrada && !validarTitular
            ? resultado with { Estado = EstadoFiscal.SinConfirmar, Mensaje = "El TrackId recibido aún no aparece. Vuelve a consultar." }
            : resultado with { TrackId = trackId };
    }

    private async Task<string> TokenAsync(CancellationToken cancelacion)
    {
        var identidad = (configuracion.Ambiente, configuracion.Rnc, configuracion.HuellaCertificado);
        if (Tokens.TryGetValue(identidad, out var token) && token.Expira > DateTimeOffset.UtcNow.AddMinutes(2))
            return token.Valor;
        var url = $"{Ecf}/autenticacion/api/autenticacion";
        var semilla = await PeticionAsync(HttpMethod.Get, url + "/semilla", null, null, cancelacion, "application/xml");
        using var certificado = XmlFiscal.BuscarCertificado(configuracion.HuellaCertificado);
        var (firma, _) = XmlFiscal.Firmar(semilla, certificado);
        using var contenido = ArchivoXml(firma, "semilla.xml");
        var respuesta = await PeticionAsync(HttpMethod.Post, url + "/validarsemilla", contenido, null, cancelacion);
        using var json = JsonDocument.Parse(respuesta);
        var valor = Texto(json.RootElement, "token");
        if (string.IsNullOrEmpty(valor) || !DateTimeOffset.TryParse(Texto(json.RootElement, "expira"), out var expira))
            throw new HttpRequestException("La DGII no devolvió un token válido.");
        Tokens[identidad] = (valor, expira);
        return valor;
    }

    private static async Task<string> PeticionAsync(HttpMethod metodo, string url, HttpContent? contenido,
        string? token, CancellationToken cancelacion, string formato = "application/json")
    {
        using var peticion = new HttpRequestMessage(metodo, url) { Content = contenido };
        peticion.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(formato));
        if (token != null) peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var respuesta = await Cliente.SendAsync(peticion, cancelacion);
        // El servicio puede devolver un rechazo estructurado en HTTP 400.
        if (respuesta.StatusCode == System.Net.HttpStatusCode.BadRequest && token != null && metodo == HttpMethod.Post)
            return await respuesta.Content.ReadAsStringAsync(cancelacion);
        respuesta.EnsureSuccessStatusCode();
        return await respuesta.Content.ReadAsStringAsync(cancelacion);
    }

    private static MultipartFormDataContent ArchivoXml(string xml, string nombre)
    {
        var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(xml, Encoding.UTF8, "text/xml"), "xml", nombre);
        return multipart;
    }

    internal static ResultadoFiscal Interpretar(string respuesta)
    {
        using var json = JsonDocument.Parse(respuesta);
        var raiz = json.RootElement;
        var estado = (Texto(raiz, "estado") ?? "").Trim();
        var resultado = estado.ToLowerInvariant() switch
        {
            "aceptado" => EstadoFiscal.Aceptada,
            "aceptado condicional" => EstadoFiscal.AceptadaCondicional,
            "rechazado" => EstadoFiscal.Rechazada,
            "en proceso" => EstadoFiscal.EnProceso,
            "no encontrado" => EstadoFiscal.NoEncontrada,
            _ => EstadoFiscal.SinConfirmar
        };
        var mensajes = Campo(raiz, "mensajes");
        string observaciones = mensajes.ValueKind == JsonValueKind.Array
            ? string.Join(" · ", mensajes.EnumerateArray().Select(m => Texto(m, "valor")).Where(v => !string.IsNullOrWhiteSpace(v)))
            : "";
        var mensaje = observaciones.Length > 0 ? observaciones
            : Texto(raiz, "mensaje") ?? Texto(raiz, "error") ?? (estado.Length > 0 ? estado : "Respuesta sin estado reconocido.");
        return new(resultado, mensaje, respuesta, Texto(raiz, "trackId"));
    }

    private static string? Texto(JsonElement raiz, string nombre)
    {
        var campo = Campo(raiz, nombre);
        return campo.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : campo.ToString();
    }

    private static JsonElement Campo(JsonElement raiz, string nombre)
    {
        if (raiz.ValueKind == JsonValueKind.Object)
            foreach (var valor in raiz.EnumerateObject())
                if (valor.Name.Equals(nombre, StringComparison.OrdinalIgnoreCase)) return valor.Value;
        return default;
    }
}

