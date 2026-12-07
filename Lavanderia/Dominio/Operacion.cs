namespace Lavanderia.Dominio;

public enum Rol { Empleado, Administrador, Registro }
public enum TipoServicio { Lavado, Planchado }
public enum TipoEquipo { Lavadora, Secadora }

public sealed class Sesion
{
    internal Sesion(int id, string usuario, Rol rol) => (Id, Usuario, Rol) = (id, usuario, rol);
    public int Id { get; }
    public string Usuario { get; }
    public Rol Rol { get; }
}

public sealed record EntradaCatalogo(int Id, string Nombre, TipoServicio Tipo, decimal Tarifa, bool Activo)
{
    public Servicio CrearServicio() => Tipo switch
    {
        TipoServicio.Lavado => new LavadoPorLibra(Nombre, Tarifa, Id),
        TipoServicio.Planchado => new PlanchadoPorPieza(Nombre, Tarifa, Id),
        _ => throw new ArgumentOutOfRangeException(nameof(Tipo))
    };
}

public sealed record Equipo(int Id, string Nombre, TipoEquipo Tipo, bool Disponible);
public sealed record CuentaOperativa(int Id, string Usuario, Rol Rol);
public sealed record Actividad(DateTimeOffset Fecha, string Usuario, string Tipo, string Registro,
    string Resultado, string? Antes, string? Despues);

public enum Prioridad { Vencido, EnRiesgo, Urgente, Normal }
public sealed record RetiroPendiente(Pedido Pedido, Prioridad Prioridad, DateTime? Proyeccion, string Motivo);

public static class TableroRetiros
{
    public static IReadOnlyList<RetiroPendiente> Ordenar(IEnumerable<Pedido> pedidos, DateTime ahora,
        Func<Pedido, (DateTime? Hora, string? Impedimento)> proyectar, bool incluirFuturos = false) =>
        pedidos.Where(p => p.Estado < EstadoPedido.Listo &&
                (incluirFuturos || p.HoraRetiroConfirmada.Date <= ahora.Date))
            .Select(p => Clasificar(p, ahora, proyectar(p)))
            .OrderBy(fila => fila.Prioridad).ThenBy(fila => fila.Pedido.HoraRetiroConfirmada)
            .ThenBy(fila => fila.Pedido.Numero).ToList();

    private static RetiroPendiente Clasificar(Pedido pedido, DateTime ahora,
        (DateTime? Hora, string? Impedimento) proyeccion)
    {
        var retiro = pedido.HoraRetiroConfirmada;
        var riesgo = proyeccion.Impedimento ?? (proyeccion.Hora > retiro ? "La proyección supera la hora acordada." : null);
        if (riesgo is null && retiro <= ahora.AddMinutes(30)) riesgo = "Faltan 30 minutos o menos.";
        var prioridad = retiro <= ahora ? Prioridad.Vencido
            : riesgo != null ? Prioridad.EnRiesgo : pedido.MotivoUrgencia != null ? Prioridad.Urgente : Prioridad.Normal;
        var motivo = new[] { riesgo, pedido.MotivoUrgencia }.Where(texto => !string.IsNullOrEmpty(texto));
        return new(pedido, prioridad, proyeccion.Hora, string.Join(" · ", motivo));
    }
}

