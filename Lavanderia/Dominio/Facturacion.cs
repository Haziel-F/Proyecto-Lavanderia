namespace Lavanderia.Dominio;

public enum AmbienteFiscal { Local, Precertificacion, Certificacion }
public enum EstadoFiscal { Preparada, SinConfirmar, EnProceso, Aceptada, AceptadaCondicional, Rechazada, NoEncontrada }
public enum ResultadoSimulado { Aceptar, Rechazar, AceptarConObservaciones, PerderRespuesta }

public sealed record ConfiguracionFiscal(AmbienteFiscal Ambiente, string Rnc, string RazonSocial,
    string Direccion, bool AplicarItbis18, long SecuenciaDesde, long SecuenciaHasta,
    string HuellaCertificado = "", string EsquemaEcf = "", string EsquemaResumen = "")
{
    public static ConfiguracionFiscal Demo { get; } =
        new(AmbienteFiscal.Local, "000000000", "Lavandería de demostración", "Santo Domingo", false, 1, 9_999_999_999);
}

public sealed record LineaFactura(string Nombre, string Unidad, decimal Cantidad, decimal Tarifa, decimal Importe);
public sealed record DatosFactura(int Pedido, string EncF, AmbienteFiscal Ambiente, DateTimeOffset Fecha,
    string Rnc, string Emisor, string Direccion, string Cliente, string IdentificadorCliente,
    IReadOnlyList<LineaFactura> Lineas, decimal Subtotal, decimal Itbis, decimal Total)
{
    public bool UsaResumen => Total < 250_000m;
}

public sealed record FacturaElectronica(DatosFactura Datos, EstadoFiscal Estado, string XmlFirmado, string? ResumenFirmado,
    string CodigoSeguridad, string Timbre, string? TrackId, string? Respuesta, string? Mensaje, int Revision);

public sealed record ResultadoFiscal(EstadoFiscal Estado, string Mensaje, string? Respuesta = null, string? TrackId = null);

public interface IRemisionFiscal
{
    Task<ResultadoFiscal> EnviarAsync(FacturaElectronica factura, CancellationToken cancelacion);
    Task<ResultadoFiscal> ConsultarAsync(FacturaElectronica factura, CancellationToken cancelacion);
}

