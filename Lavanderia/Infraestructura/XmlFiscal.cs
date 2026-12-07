using Lavanderia.Dominio;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace Lavanderia.Infraestructura;

internal static class XmlFiscal
{
    private static readonly CultureInfo Invariante = CultureInfo.InvariantCulture;
    private static readonly Lazy<X509Certificate2> CertificadoDemo = new(() =>
    {
        using var rsa = RSA.Create(2048);
        var solicitud = new CertificateRequest("CN=Lavanderia - Prueba local", rsa, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return solicitud.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    });

    public static FacturaElectronica Crear(DatosFactura datos, ConfiguracionFiscal configuracion)
    {
        using var certificado = datos.Ambiente == AmbienteFiscal.Local ? null : BuscarCertificado(configuracion.HuellaCertificado);
        var firma = certificado ?? CertificadoDemo.Value;
        var fecha = datos.Fecha.ToString("dd-MM-yyyy", Invariante);
        var horaFirma = datos.Fecha.ToString("dd-MM-yyyy HH:mm:ss", Invariante);
        bool gravado = configuracion.AplicarItbis18;
        var ecf = new XElement("ECF", new XElement("Encabezado",
            new XElement("Version", "1.0"), Identificacion(datos, gravado, false),
            new XElement("Emisor", new XElement("RNCEmisor", datos.Rnc),
                new XElement("RazonSocialEmisor", datos.Emisor), new XElement("DireccionEmisor", datos.Direccion),
                new XElement("FechaEmision", fecha)),
            Comprador(datos), Totales(datos, gravado, false)),
            new XElement("DetallesItems", datos.Lineas.Select((linea, indice) =>
                new XElement("Item", new XElement("NumeroLinea", indice + 1), new XElement("IndicadorFacturacion", gravado ? 1 : 4),
                    new XElement("NombreItem", linea.Nombre), new XElement("IndicadorBienoServicio", 2),
                    new XElement("CantidadItem", Monto(linea.Cantidad)), new XElement("UnidadMedida", linea.Unidad == "lb" ? 23 : 34),
                    new XElement("PrecioUnitarioItem", Monto(linea.Tarifa)),
                    new XElement("MontoItem", Monto(linea.Importe))))),
            new XElement("FechaHoraFirma", horaFirma));
        var (xml, seguridad) = Firmar(ecf.ToString(SaveOptions.DisableFormatting), firma);
        ValidarSiConfigurado(xml, configuracion.EsquemaEcf, "ECF");

        string? resumen = null;
        if (datos.UsaResumen)
        {
            var documento = new XElement("RFCE", new XElement("Encabezado",
                new XElement("Version", "1.0"), Identificacion(datos, gravado, true),
                new XElement("Emisor", new XElement("RNCEmisor", datos.Rnc), new XElement("RazonSocialEmisor", datos.Emisor),
                    new XElement("FechaEmision", fecha)),
                Comprador(datos), Totales(datos, gravado, true), new XElement("CodigoSeguridadeCF", seguridad)));
            (resumen, _) = Firmar(documento.ToString(SaveOptions.DisableFormatting), firma);
            ValidarSiConfigurado(resumen, configuracion.EsquemaResumen, "RFCE");
        }

        var timbre = datos.Ambiente == AmbienteFiscal.Local
            ? $"PRUEBA LOCAL | {datos.EncF} | DOP {Monto(datos.Total)} | {seguridad}"
            : Timbre(datos, seguridad, fecha, horaFirma);
        return new FacturaElectronica(datos, EstadoFiscal.Preparada, xml, resumen, seguridad, timbre, null, null, null, 0);
    }

    private static XElement Identificacion(DatosFactura d, bool gravado, bool resumen) =>
        new("IdDoc", new XElement("TipoeCF", 32), new XElement("eNCF", d.EncF),
            gravado && !resumen ? new XElement("IndicadorMontoGravado", 1) : null,
            new XElement("TipoIngresos", "01"), new XElement("TipoPago", 1));

    private static XElement Comprador(DatosFactura d) =>
        new("Comprador", d.IdentificadorCliente.Length == 0 ? null : new XElement("RNCComprador", d.IdentificadorCliente),
            new XElement("RazonSocialComprador", d.Cliente));

    private static XElement Totales(DatosFactura d, bool gravado, bool resumen)
    {
        var totales = new XElement("Totales");
        if (gravado)
        {
            totales.Add(new XElement("MontoGravadoTotal", Monto(d.Subtotal)), new XElement("MontoGravadoI1", Monto(d.Subtotal)));
            if (!resumen) totales.Add(new XElement("ITBIS1", 18));
            totales.Add(new XElement("TotalITBIS", Monto(d.Itbis)), new XElement("TotalITBIS1", Monto(d.Itbis)));
        }
        else totales.Add(new XElement("MontoExento", Monto(d.Subtotal)));
        totales.Add(new XElement("MontoTotal", Monto(d.Total)));
        return totales;
    }

    internal static string Monto(decimal monto) => monto.ToString("0.00", Invariante);

    private static string Timbre(DatosFactura d, string seguridad, string fecha, string horaFirma)
    {
        var datos = $"rncemisor={d.Rnc}&encf={d.EncF}&montototal={Monto(d.Total)}&codigoseguridad={Uri.EscapeDataString(seguridad)}";
        var ambiente = RutaAmbiente(d.Ambiente);
        return d.UsaResumen ? $"https://fc.dgii.gov.do/{ambiente}/consultatimbrefc?{datos}"
            : $"https://ecf.dgii.gov.do/{ambiente}/consultatimbre?{datos}&rnccomprador={d.IdentificadorCliente}" +
                $"&fechaemision={fecha}&fechafirma={Uri.EscapeDataString(horaFirma)}";
    }

    internal static string RutaAmbiente(AmbienteFiscal ambiente) => ambiente switch
    {
        AmbienteFiscal.Precertificacion => "testecf",
        AmbienteFiscal.Certificacion => "certecf",
        _ => throw new InvalidOperationException("El ambiente local no realiza envíos a la DGII.")
    };

    internal static X509Certificate2 BuscarCertificado(string huella)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly);
        var encontrados = store.Certificates.Find(X509FindType.FindByThumbprint, huella.Replace(" ", ""), false);
        X509Certificate2? seleccionado = null;
        foreach (var certificado in encontrados)
        {
            if (seleccionado == null && certificado.HasPrivateKey && certificado.NotBefore <= DateTime.Now &&
                certificado.NotAfter > DateTime.Now)
            {
                seleccionado = certificado;
                continue;
            }
            certificado.Dispose();
        }
        return seleccionado ?? throw new InvalidOperationException("El certificado debe estar vigente y tener clave privada en el almacén personal de Windows.");
    }

    internal static (string Documento, string Seguridad) Firmar(string xml, X509Certificate2 certificado)
    {
        var documento = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using var lector = XmlReader.Create(new StringReader(xml), ConfiguracionXml());
        documento.Load(lector);
        using var clave = certificado.GetRSAPrivateKey() ?? throw new InvalidOperationException("La firma fiscal requiere una clave RSA.");
        var firma = new SignedXml(documento) { SigningKey = clave, KeyInfo = new KeyInfo() };
        firma.SignedInfo!.SignatureMethod = SignedXml.XmlDsigRSASHA256Url;
        var referencia = new Reference("") { DigestMethod = SignedXml.XmlDsigSHA256Url };
        referencia.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        firma.AddReference(referencia);
        firma.KeyInfo.AddClause(new KeyInfoX509Data(certificado));
        firma.ComputeSignature();
        documento.DocumentElement!.AppendChild(documento.ImportNode(firma.GetXml(), true));
        var seguridad = Convert.ToBase64String(firma.Signature.SignatureValue!)[..6];
        return (documento.OuterXml, seguridad);
    }

    private static XmlReaderSettings ConfiguracionXml() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 4_000_000
    };

    private static void ValidarSiConfigurado(string xml, string ruta, string raiz)
    {
        if (string.IsNullOrWhiteSpace(ruta)) return;
        try
        {
            var configuracion = ConfiguracionXml();
            using var lectorEsquema = XmlReader.Create(ruta, configuracion);
            configuracion.Schemas.Add(null, lectorEsquema);
            configuracion.Schemas.Compile();
            if (!configuracion.Schemas.GlobalElements.Contains(new XmlQualifiedName(raiz)))
                throw new InvalidOperationException($"Selecciona el XSD oficial para {raiz}.");
            configuracion.ValidationType = ValidationType.Schema;
            using var lector = XmlReader.Create(new StringReader(xml), configuracion);
            while (lector.Read()) { }
        }
        catch (Exception ex) when (ex is XmlSchemaException or IOException or XmlException)
        {
            throw new InvalidOperationException($"No pasó la validación del esquema {raiz}: {ex.Message}", ex);
        }
    }
}

