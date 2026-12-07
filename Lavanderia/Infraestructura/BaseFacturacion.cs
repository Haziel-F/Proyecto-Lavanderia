using Lavanderia.Dominio;
using MySqlConnector;
using System.Globalization;
using System.Text.Json;

namespace Lavanderia.Infraestructura;

public sealed partial class BaseLavanderia
{
    public ConfiguracionFiscal? ObtenerConfiguracionFiscal(AmbienteFiscal ambiente) =>
        Leer("SELECT Valor FROM ConfiguracionesFiscales WHERE Ambiente=@ambiente",
            r => JsonSerializer.Deserialize<ConfiguracionFiscal>(r.GetString(0))!, ("@ambiente", ambiente))
            .SingleOrDefault() ?? (ambiente == AmbienteFiscal.Local ? ConfiguracionFiscal.Demo : null);

    public void GuardarConfiguracionFiscal(Sesion actor, ConfiguracionFiscal configuracion) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        if (!Enum.IsDefined(configuracion.Ambiente) || configuracion.Rnc.Length is not (9 or 11) ||
            !configuracion.Rnc.All(char.IsAsciiDigit) || string.IsNullOrWhiteSpace(configuracion.RazonSocial) ||
            string.IsNullOrWhiteSpace(configuracion.Direccion) || configuracion.RazonSocial.Length > 150 ||
            configuracion.Direccion.Length > 100 || configuracion.SecuenciaDesde < 1 ||
            configuracion.SecuenciaHasta > 9_999_999_999 || configuracion.SecuenciaHasta < configuracion.SecuenciaDesde)
            throw new ArgumentException("Revisa el RNC, los datos del negocio y el rango de secuencias.");
        if (configuracion.Ambiente != AmbienteFiscal.Local)
        {
            if (configuracion.Rnc.All(c => c == '0') || !File.Exists(configuracion.EsquemaEcf) ||
                !File.Exists(configuracion.EsquemaResumen))
                throw new ArgumentException("Indica el RNC y selecciona los dos esquemas oficiales de la DGII.");
            using var certificado = XmlFiscal.BuscarCertificado(configuracion.HuellaCertificado);
        }
        Ejecutar(tx, """
            INSERT INTO ConfiguracionesFiscales VALUES(@ambiente,@valor)
            ON DUPLICATE KEY UPDATE Valor=@valor
            """, ("@ambiente", configuracion.Ambiente), ("@valor", JsonSerializer.Serialize(configuracion)));
        Registrar(tx, actor, "Factura", $"Configuración · {configuracion.Ambiente}", despues: configuracion.Rnc);
    });

    private const string ColumnasFactura =
        "Datos,Estado,XML,Resumen,Seguridad,Timbre,TrackId,Respuesta,Mensaje,Revision";

    public FacturaElectronica? ObtenerFactura(int pedido, AmbienteFiscal ambiente) =>
        Leer($"SELECT {ColumnasFactura} FROM Facturas WHERE Pedido=@pedido AND Ambiente=@ambiente",
            LeerFactura, ("@pedido", pedido), ("@ambiente", ambiente)).SingleOrDefault();

    private static FacturaElectronica LeerFactura(MySqlDataReader r) =>
        new(JsonSerializer.Deserialize<DatosFactura>(r.GetString(0))!, (EstadoFiscal)r.GetInt32(1),
            r.GetString(2), Opcional(r, 3), r.GetString(4), r.GetString(5), Opcional(r, 6), Opcional(r, 7),
            Opcional(r, 8), r.GetInt32(9));

    public FacturaElectronica PrepararFactura(Sesion actor, int pedido, AmbienteFiscal ambiente, string identificador)
    {
        var configuracion = ObtenerConfiguracionFiscal(ambiente) ??
            throw new InvalidOperationException("El administrador debe configurar este ambiente de facturación.");
        return Escribir(tx =>
        {
            ExigirCuentaActiva(tx, actor);
            if (ambiente != AmbienteFiscal.Local) ExigirRegistro(tx, actor);
            var guardada = Leer(tx, $"SELECT {ColumnasFactura} FROM Facturas WHERE Pedido=@pedido AND Ambiente=@ambiente",
                LeerFactura, ("@pedido", pedido), ("@ambiente", ambiente)).SingleOrDefault();
            if (guardada != null) return guardada;

            var anterior = Convert.ToInt64(Escalar(tx, """
                SELECT coalesce(MAX(Secuencia),0) FROM Facturas WHERE Ambiente=@ambiente AND Rnc=@rnc
                """, ("@ambiente", ambiente), ("@rnc", configuracion.Rnc)));
            long secuencia = Math.Max(configuracion.SecuenciaDesde, anterior + 1);
            if (secuencia > configuracion.SecuenciaHasta) throw new InvalidOperationException("Se agotaron las secuencias configuradas.");
            var orden = LeerPedidos(tx, pedido).Single();
            var lineas = orden.Detalles.Select(d => new LineaFactura(d.Servicio.Nombre, d.UnidadAplicada,
                d.Cantidad, d.TarifaAplicada, d.CalcularSubtotal())).ToArray();
            var total = lineas.Sum(l => l.Importe);
            var subtotal = configuracion.AplicarItbis18 ? decimal.Round(total / 1.18m, 2, MidpointRounding.AwayFromZero) : total;
            identificador = identificador.Trim();
            if ((identificador.Length > 0 && (identificador.Length is not (9 or 11) || !identificador.All(char.IsAsciiDigit))) ||
                (total >= 250_000m && identificador.Length == 0))
                throw new ArgumentException("Indica un RNC o cédula válido. Es obligatorio desde RD$ 250,000.");

            var datos = new DatosFactura(pedido, "E32" + secuencia.ToString("D10", CultureInfo.InvariantCulture), ambiente,
                reloj(), configuracion.Rnc, configuracion.RazonSocial, configuracion.Direccion, orden.Cliente.Nombre,
                identificador, lineas, subtotal, total - subtotal, total);
            var factura = XmlFiscal.Crear(datos, configuracion);
            Ejecutar(tx, """
                INSERT INTO Facturas(Pedido,Ambiente,Rnc,Secuencia,Datos,Estado,XML,Resumen,Seguridad,Timbre)
                VALUES(@pedido,@ambiente,@rnc,@seq,@datos,@estado,@xml,@resumen,@seguridad,@timbre)
                """, ("@pedido", pedido), ("@ambiente", ambiente), ("@rnc", datos.Rnc), ("@seq", secuencia),
                ("@datos", JsonSerializer.Serialize(datos)), ("@estado", factura.Estado), ("@xml", factura.XmlFirmado),
                ("@resumen", factura.ResumenFirmado), ("@seguridad", factura.CodigoSeguridad), ("@timbre", factura.Timbre));
            Registrar(tx, actor, "Factura", $"{ambiente} · {datos.EncF} · Pedido {pedido}", "Preparada");
            return factura;
        });
    }

    public FacturaElectronica GuardarResultadoFiscal(Sesion actor, FacturaElectronica factura, ResultadoFiscal resultado) => Escribir(tx =>
    {
        ExigirCuentaActiva(tx, actor);
        if (factura.Datos.Ambiente != AmbienteFiscal.Local) ExigirRegistro(tx, actor);
        int cambios = Ejecutar(tx, """
            UPDATE Facturas SET Estado=@estado, TrackId=coalesce(@track,TrackId), Respuesta=coalesce(@respuesta,Respuesta),
            Mensaje=@mensaje, Revision=Revision+1 WHERE Pedido=@pedido AND Ambiente=@ambiente AND Revision=@revision
            """, ("@estado", resultado.Estado), ("@track", resultado.TrackId), ("@respuesta", resultado.Respuesta),
            ("@mensaje", resultado.Mensaje), ("@pedido", factura.Datos.Pedido), ("@ambiente", factura.Datos.Ambiente),
            ("@revision", factura.Revision));
        if (cambios != 1) throw new InvalidOperationException("La factura cambió. Vuelve a abrirla para consultar el estado.");
        Registrar(tx, actor, "Factura", $"{factura.Datos.Ambiente} · {factura.Datos.EncF} · Pedido {factura.Datos.Pedido}",
            resultado.Estado.ToString(), factura.Estado.ToString(), resultado.Mensaje);
        return factura with
        {
            Estado = resultado.Estado,
            Mensaje = resultado.Mensaje,
            TrackId = resultado.TrackId ?? factura.TrackId,
            Respuesta = resultado.Respuesta ?? factura.Respuesta,
            Revision = factura.Revision + 1
        };
    });

    internal bool PuedeReintentar(FacturaElectronica factura)
    {
        if (factura.Datos.Ambiente == AmbienteFiscal.Local) return true;
        var ultimoIntento = Leer("""
            SELECT Fecha FROM Bitacora WHERE Tipo='Factura' AND Registro=@registro AND Resultado='SinConfirmar'
            ORDER BY Id DESC LIMIT 1
            """, r => DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture),
            ("@registro", $"{factura.Datos.Ambiente} · {factura.Datos.EncF} · Pedido {factura.Datos.Pedido}"));
        return ultimoIntento.Count == 0 || reloj() - ultimoIntento[0] >= TimeSpan.FromSeconds(30);
    }

    internal ResultadoFiscal SimularEnvio(FacturaElectronica factura, ResultadoFiscal resultado) => Escribir(tx =>
    {
        Ejecutar(tx, "INSERT INTO SimuladorFiscal VALUES(@encf,@rnc,@resultado) ON DUPLICATE KEY UPDATE EncF=@encf",
            ("@encf", factura.Datos.EncF), ("@rnc", factura.Datos.Rnc), ("@resultado", JsonSerializer.Serialize(resultado)));
        return JsonSerializer.Deserialize<ResultadoFiscal>((string)Escalar(tx,
            "SELECT Resultado FROM SimuladorFiscal WHERE EncF=@encf AND Rnc=@rnc",
            ("@encf", factura.Datos.EncF), ("@rnc", factura.Datos.Rnc))!)!;
    });

    internal ResultadoFiscal? ConsultarSimulacion(FacturaElectronica factura) =>
        Leer("SELECT Resultado FROM SimuladorFiscal WHERE EncF=@encf AND Rnc=@rnc",
            r => JsonSerializer.Deserialize<ResultadoFiscal>(r.GetString(0)),
            ("@encf", factura.Datos.EncF), ("@rnc", factura.Datos.Rnc)).SingleOrDefault();
}

