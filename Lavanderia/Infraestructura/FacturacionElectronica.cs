using Lavanderia.Dominio;
using System.Text.Json;

namespace Lavanderia.Infraestructura;

public sealed class FacturacionElectronica(BaseLavanderia datos)
{
    private static readonly SemaphoreSlim EnvioEnCurso = new(1, 1);

    public async Task<FacturaElectronica> ProcesarAsync(Sesion actor, FacturaElectronica factura, IRemisionFiscal remision,
        bool intentarEnvio, CancellationToken cancelacion = default)
    {
        await EnvioEnCurso.WaitAsync(cancelacion);
        try
        {
            var actual = datos.ObtenerFactura(factura.Datos.Pedido, factura.Datos.Ambiente)
                ?? throw new InvalidOperationException("No se encontró la factura.");
            if (actual.Estado is EstadoFiscal.Aceptada or EstadoFiscal.AceptadaCondicional or EstadoFiscal.Rechazada)
                return actual;
            try
            {
                if (actual.Estado != EstadoFiscal.Preparada)
                {
                    var consulta = await remision.ConsultarAsync(actual, cancelacion);
                    actual = datos.GuardarResultadoFiscal(actor, actual, consulta);
                    if (consulta.Estado != EstadoFiscal.NoEncontrada || !intentarEnvio) return actual;
                    if (!datos.PuedeReintentar(actual))
                        return actual with { Mensaje = "La DGII aún no encuentra el envío. Espera 30 segundos desde el último intento para reenviar." };
                }
                else if (!intentarEnvio) return actual;

                actual = datos.GuardarResultadoFiscal(actor, actual,
                    new(EstadoFiscal.SinConfirmar, "Envío iniciado. Consulta el estado si se interrumpe la comunicación."));
                var respuesta = await remision.EnviarAsync(actual, cancelacion);
                return datos.GuardarResultadoFiscal(actor, actual, respuesta);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                return datos.GuardarResultadoFiscal(actor, actual, new(EstadoFiscal.SinConfirmar,
                    $"No se pudo confirmar el estado. Consulta antes de reintentar. {ex.Message}"));
            }
        }
        finally { EnvioEnCurso.Release(); }
    }

    public async Task<FacturaElectronica> RecuperarTrackAsync(Sesion actor, FacturaElectronica factura, string trackId)
    {
        await EnvioEnCurso.WaitAsync();
        try
        {
            var actual = datos.ObtenerFactura(factura.Datos.Pedido, factura.Datos.Ambiente)
                ?? throw new InvalidOperationException("No se encontró la factura.");
            if (actual.Datos.Ambiente != AmbienteFiscal.Certificacion || actual.Estado != EstadoFiscal.SinConfirmar ||
                actual.Datos.UsaResumen || actual.TrackId != null)
                throw new InvalidOperationException("Esta factura no requiere recuperar un TrackId.");
            trackId = trackId.Trim();
            if (trackId.Length is < 1 or > 100) throw new ArgumentException("Escribe el TrackId del Portal de Certificación.");
            var remision = (RemisionDgii)CrearRemision(actual, ResultadoSimulado.Aceptar);
            var resultado = await remision.ConsultarTrackAsync(actual, trackId, true, CancellationToken.None);
            return datos.GuardarResultadoFiscal(actor, actual, resultado);
        }
        finally { EnvioEnCurso.Release(); }
    }

    public IRemisionFiscal CrearRemision(FacturaElectronica factura, ResultadoSimulado resultado)
    {
        if (factura.Datos.Ambiente == AmbienteFiscal.Local) return new RemisionLocal(datos, resultado);
        var configuracion = datos.ObtenerConfiguracionFiscal(factura.Datos.Ambiente);
        if (configuracion?.Rnc != factura.Datos.Rnc)
            throw new InvalidOperationException("La configuración activa para este ambiente no corresponde al emisor de la factura.");
        return new RemisionDgii(configuracion);
    }
}

internal sealed class RemisionLocal(BaseLavanderia datos, ResultadoSimulado resultado) : IRemisionFiscal
{
    public Task<ResultadoFiscal> EnviarAsync(FacturaElectronica factura, CancellationToken cancelacion)
    {
        cancelacion.ThrowIfCancellationRequested();
        var (estado, mensaje) = resultado switch
        {
            ResultadoSimulado.Rechazar => (EstadoFiscal.Rechazada, "Rechazo simulado de los datos."),
            ResultadoSimulado.AceptarConObservaciones => (EstadoFiscal.AceptadaCondicional, "Aceptación condicional simulada."),
            _ => (EstadoFiscal.Aceptada, "Aceptada por el simulador local.")
        };
        var guardado = datos.SimularEnvio(factura, new(estado, mensaje,
            JsonSerializer.Serialize(new { ambiente = "local", estado = estado.ToString(), mensaje }),
            factura.Datos.UsaResumen ? null : "LOCAL-" + factura.Datos.EncF));
        if (resultado == ResultadoSimulado.PerderRespuesta)
            throw new HttpRequestException("Pérdida simulada de la respuesta después de recibir la factura.");
        return Task.FromResult(guardado);
    }

    public Task<ResultadoFiscal> ConsultarAsync(FacturaElectronica factura, CancellationToken cancelacion)
    {
        cancelacion.ThrowIfCancellationRequested();
        return Task.FromResult(datos.ConsultarSimulacion(factura)
            ?? new ResultadoFiscal(EstadoFiscal.NoEncontrada, "El simulador no tiene registro de este envío."));
    }
}

