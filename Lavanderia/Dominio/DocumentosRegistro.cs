namespace Lavanderia.Dominio;

public sealed record PerfilNegocio(string Nombre, string Rnc, string Direccion, string Telefono, string Correo);

public sealed record DetalleServicios(int Pedido, DateTimeOffset Fecha, PerfilNegocio Emisor, Cliente Cliente,
    IReadOnlyList<LineaFactura> Lineas, decimal Total);

public sealed record ComprobanteRegistrado(string EncF, int Tipo, byte[] Pdf);
