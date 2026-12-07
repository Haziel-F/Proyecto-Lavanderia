using Lavanderia.Dominio;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using QRCoder;
using System.Drawing.Printing;
using System.Globalization;

namespace Lavanderia.Presentacion;

public sealed class DocumentoFiscal(FacturaElectronica factura)
{
    private const int Ancho = 612, Alto = 792, Margen = 42, LineasPorPagina = 14;
    private static readonly XBrush Tinta = new XSolidBrush(XColor.FromArgb(24, 49, 56));
    private static readonly XBrush Secundario = new XSolidBrush(XColor.FromArgb(62, 82, 87));
    private static readonly XBrush Acento = new XSolidBrush(XColor.FromArgb(16, 93, 86));
    private static readonly XBrush Fondo = new XSolidBrush(XColor.FromArgb(232, 241, 239));
    private static readonly XBrush Alerta = new XSolidBrush(XColor.FromArgb(143, 44, 38));
    private static readonly CultureInfo Cultura = CultureInfo.GetCultureInfo("es-DO");
    public int Paginas => Math.Max(1, (factura.Datos.Lineas.Count + LineasPorPagina - 1) / LineasPorPagina);

    public void GuardarPdf(string archivo)
    {
        using var pdf = new PdfDocument();
        pdf.Info.Title = $"Factura de consumo electrónica {factura.Datos.EncF} · Prueba";
        for (int i = 0; i < Paginas; i++)
        {
            var pagina = pdf.AddPage();
            pagina.Size = PageSize.Letter;
            using var grafico = XGraphics.FromPdfPage(pagina);
            Dibujar(grafico, i);
        }
        pdf.Save(archivo);
    }

    public Bitmap VistaPrevia(int pagina)
    {
        var imagen = new Bitmap(Ancho * 2, Alto * 2);
        imagen.SetResolution(144, 144);
        using var dibujo = Graphics.FromImage(imagen);
        dibujo.Clear(Color.White);
        using var grafico = XGraphics.FromGraphics(dibujo, new XSize(Ancho, Alto), XGraphicsUnit.Point);
        grafico.ScaleTransform(2);
        Dibujar(grafico, pagina);
        return imagen;
    }

    public PrintDocument CrearImpresion() => CrearImpresion($"{factura.Datos.EncF} - Prueba", Paginas, VistaPrevia);

    internal static PrintDocument CrearImpresion(string nombre, int paginas, Func<int, Bitmap> vistaPrevia)
    {
        var imprimir = new PrintDocument { DocumentName = nombre };
        imprimir.DefaultPageSettings.PaperSize = new PaperSize("Carta", 850, 1100);
        int pagina = 0;
        imprimir.BeginPrint += (_, _) => pagina = 0;
        imprimir.PrintPage += (_, e) =>
        {
            using var imagen = vistaPrevia(pagina++);
            var grafico = e.Graphics!;
            grafico.PageUnit = GraphicsUnit.Point;
            var destino = new RectangleF(-e.PageSettings.HardMarginX * .72f,
                -e.PageSettings.HardMarginY * .72f, Ancho, Alto);
            grafico.DrawImage(imagen, destino);
            e.HasMorePages = pagina < paginas;
        };
        return imprimir;
    }

    private void Dibujar(XGraphics g, int pagina)
    {
        var d = factura.Datos;
        var grande = new XFont("Segoe UI", 19, XFontStyleEx.Bold);
        var normal = new XFont("Segoe UI", 10);
        var pequeno = new XFont("Segoe UI", 9);
        var fuerte = new XFont("Segoe UI", 10, XFontStyleEx.Bold);
        var derecha = XStringFormats.TopRight;

        g.DrawRectangle(Acento, Margen, 42, 32, 4);
        g.DrawString("Factura de consumo electrónica", grande, Tinta, new XRect(Margen, 53, 490, 28), XStringFormats.TopLeft);
        g.DrawString("PRUEBA", fuerte, Alerta, new XRect(450, 83, 120, 18), derecha);
        g.DrawString($"Tipo 32 · e-NCF {d.EncF}", fuerte, Acento, new XRect(Margen, 83, 330, 18), XStringFormats.TopLeft);
        g.DrawString($"Fecha de emisión  {d.Fecha:dd/MM/yyyy HH:mm:ss}", pequeno, Secundario, new XPoint(Margen, 113));
        g.DrawString($"Pedido n.º {d.Pedido}", pequeno, Secundario, new XPoint(Margen, 128));

        g.DrawString("Emisor", fuerte, Tinta, new XPoint(Margen, 153));
        g.DrawString("Cliente", fuerte, Tinta, new XPoint(337, 153));
        DibujarTextoAjustado(g, d.Emisor, normal, Tinta, Margen, 170, 270, 2);
        DibujarTextoAjustado(g, d.Cliente, normal, Tinta, 337, 170, 232, 2);
        g.DrawString($"RNC {d.Rnc}", pequeno, Secundario, new XPoint(Margen, 200));
        if (d.IdentificadorCliente.Length > 0)
            g.DrawString($"Identificación {d.IdentificadorCliente}", pequeno, Secundario, new XPoint(337, 200));
        DibujarTextoAjustado(g, d.Direccion, pequeno, Secundario, Margen, 216, 270, 2);

        g.DrawRectangle(Fondo, Margen, 237, Ancho - 2 * Margen, 24);
        g.DrawString("Servicio", fuerte, Tinta, new XPoint(50, 253));
        g.DrawString("Cantidad", fuerte, Tinta, new XPoint(295, 253));
        g.DrawString("Tarifa", fuerte, Tinta, new XRect(392, 243, 64, 14), derecha);
        g.DrawString("Importe", fuerte, Tinta, new XRect(486, 243, 75, 14), derecha);

        double y = 267;
        foreach (var linea in d.Lineas.Skip(pagina * LineasPorPagina).Take(LineasPorPagina))
        {
            DibujarTextoAjustado(g, linea.Nombre, pequeno, Tinta, 50, y + 11, 232, 2);
            g.DrawString($"{linea.Cantidad:0.##} {linea.Unidad}", pequeno, Tinta, new XPoint(295, y + 11));
            g.DrawString(Moneda(linea.Tarifa), pequeno, Tinta, new XRect(381, y + 1, 75, 13), derecha);
            g.DrawString(Moneda(linea.Importe), pequeno, Tinta, new XRect(466, y + 1, 95, 13), derecha);
            g.DrawLine(XPens.LightGray, Margen, y + 24, Ancho - Margen, y + 24);
            y += 25;
        }

        if (pagina == Paginas - 1)
        {
            using var codigo = CrearQr(factura.Timbre);
            using var lienzo = new Bitmap(codigo.ModuleMatrix.Count, codigo.ModuleMatrix.Count);
            for (int fila = 0; fila < lienzo.Height; fila++)
                for (int columna = 0; columna < lienzo.Width; columna++)
                    lienzo.SetPixel(columna, fila, codigo.ModuleMatrix[fila][columna] ? Color.Black : Color.White);
            using var archivoQr = new MemoryStream();
            lienzo.Save(archivoQr, System.Drawing.Imaging.ImageFormat.Png);
            archivoQr.Position = 0;
            using var imagen = XImage.FromStream(archivoQr);
            imagen.Interpolate = false;
            double pie = Math.Max(340, y + 12);
            g.DrawImage(imagen, Margen, pie, 84, 84);
            g.DrawString($"Código de seguridad  {factura.CodigoSeguridad}", pequeno, Secundario, new XPoint(Margen, pie + 101));
            g.DrawString($"Firma  {d.Fecha:dd/MM/yyyy HH:mm:ss}", pequeno, Secundario, new XPoint(Margen, pie + 115));
            g.DrawString($"Subtotal   {Moneda(d.Subtotal)}", normal, Tinta, new XRect(341, pie + 7, 220, 16), derecha);
            g.DrawString($"ITBIS   {Moneda(d.Itbis)}", normal, Tinta, new XRect(341, pie + 28, 220, 16), derecha);
            g.DrawString($"Total   {Moneda(d.Total)}", fuerte, Acento, new XRect(341, pie + 57, 220, 17), derecha);
        }
        g.DrawString($"Página {pagina + 1} de {Paginas}", pequeno, Secundario, new XRect(365, 733, 205, 15), derecha);
    }

    private static QRCodeData CrearQr(string texto)
    {
        try { return QRCodeGenerator.GenerateQrCode(texto, QRCodeGenerator.ECCLevel.L, requestedVersion: 8); }
        catch (QRCoder.Exceptions.DataTooLongException)
        { return QRCodeGenerator.GenerateQrCode(texto, QRCodeGenerator.ECCLevel.L); }
    }

    private static string Moneda(decimal valor) => "RD$ " + valor.ToString("N2", Cultura);

    internal static void DibujarTextoAjustado(XGraphics g, string texto, XFont font, XBrush brush,
        double x, double y, double ancho, int maximoLineas)
    {
        int linea = 0;
        string pendiente = "";
        foreach (var palabra in texto.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidato = pendiente.Length == 0 ? palabra : $"{pendiente} {palabra}";
            if (pendiente.Length == 0 || g.MeasureString(candidato, font).Width <= ancho)
            {
                pendiente = candidato;
                continue;
            }
            if (linea == maximoLineas - 1)
            {
                pendiente = candidato;
                break;
            }
            g.DrawString(Ajustar(g, pendiente, font, ancho), font, brush, new XPoint(x, y + linea * 11));
            linea++;
            pendiente = palabra;
        }
        g.DrawString(Ajustar(g, pendiente, font, ancho), font, brush, new XPoint(x, y + linea * 11));
    }

    private static string Ajustar(XGraphics g, string texto, XFont font, double ancho)
    {
        if (g.MeasureString(texto, font).Width <= ancho) return texto;
        while (texto.Length > 0 && g.MeasureString(texto + "…", font).Width > ancho)
            texto = texto[..^1];
        return texto.TrimEnd() + "…";
    }
}

