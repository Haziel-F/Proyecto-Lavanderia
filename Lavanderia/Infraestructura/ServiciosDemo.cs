using Lavanderia.Dominio;

namespace Lavanderia.Infraestructura;

// Agenda del turno de ejemplo. Las reservas se reconstruyen en orden de recepción.
public sealed class EstimadorTurno(DateTime dia, IReadOnlyList<Equipo>? equipos = null, bool turnoDemo = true) : IEstimadorEntrega
{
    public DateTime Estimar(IReadOnlyList<DetallePedido> detalles, DateTime desde, IEnumerable<Pedido> anteriores)
    {
        var (hora, impedimento) = Proyectar(detalles, desde, anteriores);
        return hora ?? throw new InvalidOperationException(impedimento);
    }

    public (DateTime? Hora, string? Impedimento) Proyectar(IReadOnlyList<DetallePedido> detalles,
        DateTime desde, IEnumerable<Pedido> anteriores)
    {
        var apertura = dia.Date.AddHours(8);
        var lavadoras = equipos == null
            ? new[] { HoraLavadora(1), HoraLavadora(2) }
            : equipos.Where(e => e.Tipo == TipoEquipo.Lavadora && e.Disponible).Select(e => HoraLavadora(e.Id)).ToArray();
        var secadoras = equipos == null ? [apertura]
            : equipos.Where(e => e.Tipo == TipoEquipo.Secadora && e.Disponible).Select(_ => apertura).ToArray();
        var puestosPlanchado = new[] { turnoDemo ? dia.Date.AddHours(11).AddMinutes(50) : apertura };
        string? FaltaEquipo(IEnumerable<DetallePedido> lineas)
        {
            if (!lineas.Any(d => d.Servicio is LavadoPorLibra)) return null;
            if (lavadoras.Length == 0) return "No hay lavadoras disponibles.";
            return secadoras.Length == 0 ? "No hay secadoras disponibles." : null;
        }
        DateTime HoraLavadora(int id) => !turnoDemo ? apertura :
            id == 1 ? dia.Date.AddHours(10).AddMinutes(20) : dia.Date.AddHours(11);

        var impedimento = FaltaEquipo(detalles);
        if (impedimento != null) return (null, impedimento);

        DateTime Programar(IReadOnlyList<DetallePedido> lineas, DateTime inicio)
        {
            decimal libras = lineas.Where(d => d.Servicio is LavadoPorLibra).Sum(d => d.Cantidad);
            int cargas = (int)Math.Ceiling(libras / 16m);
            DateTime fin = inicio;
            for (int i = 0; i < cargas; i++)
            {
                var lavado = Reservar(lavadoras, inicio, 40);
                var secado = Reservar(secadoras, lavado, 30);
                if (secado > fin) fin = secado;
            }
            int piezas = (int)lineas.Where(d => d.Servicio is PlanchadoPorPieza).Sum(d => d.Cantidad);
            for (int i = 0; i < piezas; i++)
                fin = Reservar(puestosPlanchado, fin, 5);
            return FinEnHorario(fin, 10);
        }

        foreach (var pedido in anteriores.Where(p => p.Estado <= EstadoPedido.EnProceso).OrderBy(p => p.Numero))
        {
            if (FaltaEquipo(pedido.Detalles) == null)
                Programar(pedido.Detalles, !turnoDemo && pedido.RecibidoEl < desde ? desde : pedido.RecibidoEl);
        }
        return (Programar(detalles, desde), null);
    }

    private static DateTime Reservar(DateTime[] recursos, DateTime desde, int minutos)
    {
        int indice = Array.IndexOf(recursos, recursos.Min());
        var disponible = recursos[indice] > desde ? recursos[indice] : desde;
        return recursos[indice] = FinEnHorario(disponible, minutos);
    }

    private static DateTime FinEnHorario(DateTime inicio, int minutos)
    {
        var apertura = inicio.Date.AddHours(8);
        if (inicio < apertura) inicio = apertura;
        if (inicio.AddMinutes(minutos) > inicio.Date.AddHours(18))
            inicio = apertura.AddDays(1);
        return inicio.AddMinutes(minutos);
    }
}
