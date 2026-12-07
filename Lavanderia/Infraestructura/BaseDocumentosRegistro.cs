using Lavanderia.Dominio;
using MySqlConnector;
using PdfSharp.Pdf.IO;
using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Security.Cryptography.Xml;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Lavanderia.Infraestructura;

public sealed partial class BaseLavanderia
{
    public PerfilNegocio? ConsultarPerfilNegocio() =>
        Leer("SELECT Datos FROM ConfiguracionNegocio WHERE Id=1",
            r => JsonSerializer.Deserialize<PerfilNegocio>(r.GetString(0))).SingleOrDefault();

    private static PerfilNegocio PerfilParaDocumentos(MySqlTransaction tx) =>
        Leer(tx, "SELECT Datos FROM ConfiguracionNegocio WHERE Id=1",
            r => JsonSerializer.Deserialize<PerfilNegocio>(r.GetString(0))).SingleOrDefault() ??
        throw new InvalidOperationException("El administrador debe registrar los datos del negocio.");

    public void GuardarPerfilNegocio(Sesion actor, PerfilNegocio perfil) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        if (string.IsNullOrWhiteSpace(perfil.Nombre) || string.IsNullOrWhiteSpace(perfil.Direccion) ||
            perfil.Rnc.Length is not (9 or 11) || !perfil.Rnc.All(char.IsAsciiDigit) ||
            perfil.Rnc.All(c => c == '0') || !MailAddress.TryCreate(perfil.Correo, out var correo) ||
            correo.Address != perfil.Correo)
            throw new ArgumentException("Indica la razón social, el RNC o cédula, la dirección y el correo del negocio.");
        Ejecutar(tx, """
            INSERT INTO ConfiguracionNegocio VALUES(1,@datos) ON DUPLICATE KEY UPDATE Datos=@datos
            """, ("@datos", JsonSerializer.Serialize(perfil)));
        Registrar(tx, actor, "Factura", "Datos del negocio", despues: perfil.Rnc);
    });

    public DetalleServicios GenerarDetalle(Sesion actor, int numero) => Escribir(tx =>
    {
        ExigirRegistro(tx, actor);
        var guardado = Escalar(tx, "SELECT Datos FROM DocumentosRegistro WHERE Pedido=@numero", ("@numero", numero)) as string;
        if (guardado != null) return JsonSerializer.Deserialize<DetalleServicios>(guardado)!;
        var perfil = PerfilParaDocumentos(tx);
        var pedido = LeerPedidos(tx, numero).Single();
        var lineas = pedido.Detalles.Select(d => new LineaFactura(d.Servicio.Nombre, d.UnidadAplicada,
            d.Cantidad, d.TarifaAplicada, d.CalcularSubtotal())).ToArray();
        var detalle = new DetalleServicios(numero, reloj(), perfil, pedido.Cliente, lineas, pedido.CalcularTotal());
        Ejecutar(tx, "INSERT INTO DocumentosRegistro VALUES(@pedido,@datos)",
            ("@pedido", numero), ("@datos", JsonSerializer.Serialize(detalle)));
        Registrar(tx, actor, "Factura", $"Detalle de servicios · Pedido {numero}");
        return detalle;
    });

    public ComprobanteRegistrado? ConsultarComprobante(Sesion actor, int pedido) => Escribir(tx =>
    {
        ExigirRegistro(tx, actor);
        return Leer(tx, "SELECT EncF,Tipo,Pdf FROM ComprobantesRegistrados WHERE Pedido=@pedido",
            r => new ComprobanteRegistrado(r.GetString(0), r.GetInt32(1), (byte[])r[2]), ("@pedido", pedido)).SingleOrDefault();
    });

    public ComprobanteRegistrado RegistrarComprobante(Sesion actor, int numero, int tipo, string comprador, byte[] xml, byte[] pdf)
    {
        if (tipo is not (31 or 32)) throw new ArgumentException("Selecciona E31 o E32.");
        if (xml.Length > 1_000_000 || pdf.Length > 8_000_000)
            throw new ArgumentException("El XML debe pesar hasta 1 MB y el PDF hasta 8 MB.");
        var firmado = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        using var lector = XmlReader.Create(new MemoryStream(xml, false), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 1_000_000
        });
        firmado.Load(lector);
        var firmas = firmado.GetElementsByTagName("Signature", SignedXml.XmlDsigNamespaceUrl);
        if (firmas.Count != 1 || firmas[0] is not XmlElement firma || firma.ParentNode != firmado.DocumentElement)
            throw new ArgumentException("Selecciona el XML firmado del comprobante.");
        try
        {
            var verificador = new SignedXml(firmado) { Resolver = null! };
            verificador.LoadXml(firma);
            if (verificador.SignedInfo?.SignatureMethod != SignedXml.XmlDsigRSASHA256Url ||
                verificador.SignedInfo.References.Count != 1 ||
                verificador.SignedInfo.References[0] is not Reference referencia || referencia.Uri != "" ||
                referencia.DigestMethod != SignedXml.XmlDsigSHA256Url || !verificador.CheckSignature())
                throw new ArgumentException("La firma del XML es inválida o no cubre el comprobante completo.");
        }
        catch (CryptographicException ex)
        {
            throw new ArgumentException("No se pudo verificar la firma del XML.", ex);
        }
        using var contenido = new XmlNodeReader(firmado);
        var comprobante = XDocument.Load(contenido).Root;
        var encabezado = comprobante?.Element("Encabezado");
        var id = encabezado?.Element("IdDoc");
        var encf = (string?)id?.Element("eNCF") ?? "";
        if (comprobante?.Name != "ECF" ||
            (string?)id?.Element("TipoeCF") != tipo.ToString(CultureInfo.InvariantCulture) ||
            encf.Length != 13 || !encf.StartsWith($"E{tipo}", StringComparison.Ordinal) || !encf[3..].All(char.IsAsciiDigit))
            throw new ArgumentException("Selecciona el XML firmado del comprobante oficial del tipo seleccionado.");
        if (tipo == 31 && (comprador.Length is not (9 or 11) || !comprador.All(char.IsAsciiDigit) ||
            comprador != (string?)encabezado?.Element("Comprador")?.Element("RNCComprador")))
            throw new ArgumentException("La identificación del comprador debe coincidir con el XML del E31.");
        if (!decimal.TryParse((string?)encabezado?.Element("Totales")?.Element("MontoTotal"),
            NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal total))
            throw new ArgumentException("El XML debe indicar un total válido.");
        using (var archivo = PdfReader.Open(new MemoryStream(pdf, false), PdfDocumentOpenMode.Import))
            if (archivo.PageCount == 0) throw new ArgumentException("El PDF no contiene páginas.");

        return Escribir(tx =>
        {
            ExigirRegistro(tx, actor);
            var negocio = PerfilParaDocumentos(tx);
            if (negocio.Rnc != (string?)encabezado?.Element("Emisor")?.Element("RNCEmisor") ||
                total != LeerPedidos(tx, numero).Single().CalcularTotal())
                throw new ArgumentException("El RNC del emisor y el total del XML deben coincidir con el negocio y el pedido.");
            if (Escalar(tx, "SELECT Pedido FROM ComprobantesRegistrados WHERE Pedido=@pedido OR EncF=@encf",
                ("@pedido", numero), ("@encf", encf)) != null)
                throw new InvalidOperationException("Este pedido o e-NCF ya tiene un comprobante registrado.");
            Ejecutar(tx, "INSERT INTO ComprobantesRegistrados VALUES(@pedido,@encf,@tipo,@pdf,@xml)",
                ("@pedido", numero), ("@encf", encf), ("@tipo", tipo), ("@pdf", pdf), ("@xml", xml));
            Registrar(tx, actor, "Factura", $"{encf} · Pedido {numero}", "Comprobante externo registrado");
            return new ComprobanteRegistrado(encf, tipo, pdf);
        });
    }
}
