using Lavanderia.Dominio;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using System.Globalization;

namespace Lavanderia.Presentacion;

public sealed class DocumentoServicios(DetalleServicios datos)
{
    private const int Ancho = 612, Alto = 792, Margen = 48, PorPagina = 11;
    private static readonly CultureInfo Moneda = CultureInfo.GetCultureInfo("es-DO");
    private static readonly XBrush Tinta = XBrushes.Black;
    private static readonly XBrush Secundario = new XSolidBrush(XColor.FromArgb(72, 78, 81));
    public int Paginas => Math.Max(1, (datos.Lineas.Count + PorPagina - 1) / PorPagina);

    public byte[] Pdf()
    {
        using var documento = new PdfDocument();
        documento.Info.Title = $"Detalle de servicios · Pedido {datos.Pedido}";
        for (int i = 0; i < Paginas; i++)
        {
            var pagina = documento.AddPage();
            pagina.Size = PageSize.Letter;
            using var g = XGraphics.FromPdfPage(pagina);
            Dibujar(g, i);
        }
        using var salida = new MemoryStream();
        documento.Save(salida, false);
        return salida.ToArray();
    }

    public Bitmap VistaPrevia(int pagina)
    {
        var imagen = new Bitmap(Ancho * 2, Alto * 2);
        imagen.SetResolution(144, 144);
        using var dibujo = Graphics.FromImage(imagen);
        dibujo.Clear(Color.White);
        using var g = XGraphics.FromGraphics(dibujo, new XSize(Ancho, Alto), XGraphicsUnit.Point);
        g.ScaleTransform(2);
        Dibujar(g, pagina);
        return imagen;
    }

    private void Dibujar(XGraphics g, int pagina)
    {
        var titulo = new XFont("Segoe UI", 32, XFontStyleEx.Bold);
        var fuerte = new XFont("Segoe UI", 11, XFontStyleEx.Bold);
        var norma = new XFont("Segoe UI", 10);
        var pequena = new XFont("Segoe UI", 9);
        var derecha = XStringFormats.TopRight;
        var linea = new XPen(XColor.FromArgb(207, 210, 211), .6);

        g.DrawRectangle(Tinta, Margen, 45, 32, 5);
        g.DrawString("Detalle de servicios", titulo, Tinta, new XPoint(Margen, 90));
        g.DrawString($"Pedido n.º {datos.Pedido}   ·   {datos.Fecha:dd/MM/yyyy}", fuerte, Tinta, new XPoint(Margen, 117));
        g.DrawString("Documento comercial sin valor fiscal", pequena, Secundario, new XPoint(Margen, 136));
        g.DrawLine(linea, Margen, 151, Ancho - Margen, 151);

        g.DrawString("Lavandería", fuerte, Tinta, new XPoint(Margen, 175));
        g.DrawString("Cliente", fuerte, Tinta, new XPoint(328, 175));
        DocumentoFiscal.DibujarTextoAjustado(g, datos.Emisor.Nombre, norma, Tinta, Margen, 192, 258, 2);
        DocumentoFiscal.DibujarTextoAjustado(g, datos.Cliente.Nombre, norma, Tinta, 328, 192, 236, 2);
        DocumentoFiscal.DibujarTextoAjustado(g, datos.Emisor.Direccion, pequena, Secundario, Margen, 221, 258, 2);
        DocumentoFiscal.DibujarTextoAjustado(g, datos.Cliente.Correo, pequena, Secundario, 328, 221, 236, 2);
        g.DrawString($"RNC / cédula {datos.Emisor.Rnc}", pequena, Secundario, new XPoint(Margen, 250));
        DocumentoFiscal.DibujarTextoAjustado(g, datos.Cliente.Telefono, pequena, Secundario, 328, 250, 236, 1);

        const double tabla = 270, anchoTabla = Ancho - 2 * Margen;
        g.DrawRectangle(Tinta, Margen, tabla, anchoTabla, 27);
        g.DrawString("Servicio", fuerte, XBrushes.White, new XPoint(Margen + 10, tabla + 18));
        g.DrawString("Cantidad", fuerte, XBrushes.White, new XRect(285, tabla + 5, 80, 20), derecha);
        g.DrawString("Precio", fuerte, XBrushes.White, new XRect(378, tabla + 5, 80, 20), derecha);
        g.DrawString("Importe", fuerte, XBrushes.White, new XRect(474, tabla + 5, 80, 20), derecha);
        double y = tabla + 27;
        foreach (var servicio in datos.Lineas.Skip(pagina * PorPagina).Take(PorPagina))
        {
            DocumentoFiscal.DibujarTextoAjustado(g, servicio.Nombre, norma, Tinta, Margen + 10, y + 13, 219, 2);
            g.DrawString($"{servicio.Cantidad:0.##} {servicio.Unidad}", norma, Tinta, new XRect(285, y + 6, 80, 20), derecha);
            g.DrawString(Pesos(servicio.Tarifa), norma, Tinta, new XRect(370, y + 6, 88, 20), derecha);
            g.DrawString(Pesos(servicio.Importe), norma, Tinta, new XRect(459, y + 6, 95, 20), derecha);
            y += 31;
            g.DrawLine(linea, Margen, y, Ancho - Margen, y);
        }

        if (pagina + 1 == Paginas)
        {
            g.DrawString("Total del pedido", fuerte, Tinta, new XPoint(324, y + 25));
            g.DrawString(Pesos(datos.Total), fuerte, Tinta, new XRect(435, y + 13, 119, 22), derecha);
        }
        g.DrawRectangle(Tinta, Margen, 706, anchoTabla, 36);
        DocumentoFiscal.DibujarTextoAjustado(g, $"{datos.Emisor.Telefono}   {datos.Emisor.Correo}",
            pequena, XBrushes.White, Margen + 10, 721, 455, 2);
        g.DrawString($"{pagina + 1}/{Paginas}", pequena, XBrushes.White, new XRect(498, 715, 56, 18), derecha);
    }

    private static string Pesos(decimal monto) => $"RD$ {monto.ToString("N2", Moneda)}";
}
