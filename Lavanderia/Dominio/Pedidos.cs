namespace Lavanderia.Dominio;

public sealed record Cliente(string Nombre, string Telefono, string Correo)
{
    public int Id { get; init; }
    public override string ToString() => $"{Nombre} · {Telefono}";
}

public abstract class Servicio(string nombre, string unidad, decimal tarifa, int id)
{
    public int Id { get; } = id;
    public string Nombre { get; } = nombre;
    public string Unidad { get; } = unidad;
    public decimal Tarifa { get; } = tarifa;
    public abstract decimal CalcularImporte(decimal cantidad, decimal tarifa);
    public override string ToString() => Nombre;
}

public sealed class LavadoPorLibra(string nombre = "Lavado", decimal tarifa = 35m, int id = 1)
    : Servicio(nombre, "lb", tarifa, id)
{
    public override decimal CalcularImporte(decimal cantidad, decimal tarifa)
    {
        if (cantidad <= 0) throw new ArgumentOutOfRangeException(nameof(cantidad));
        return decimal.Round(cantidad * tarifa, 2, MidpointRounding.AwayFromZero);
    }
}

public sealed class PlanchadoPorPieza(string nombre = "Planchado", decimal tarifa = 50m, int id = 2)
    : Servicio(nombre, "pieza", tarifa, id)
{
    public override decimal CalcularImporte(decimal cantidad, decimal tarifa)
    {
        if (cantidad <= 0 || cantidad != decimal.Truncate(cantidad))
            throw new ArgumentOutOfRangeException(nameof(cantidad), "Indica un número entero de prendas.");
        return cantidad * tarifa;
    }
}

public sealed class DetallePedido(Servicio servicio, decimal cantidad)
{
    public Servicio Servicio { get; } = servicio;
    public decimal Cantidad { get; } = cantidad;
    public string UnidadAplicada { get; internal init; } = servicio.Unidad;
    public decimal TarifaAplicada { get; } = servicio.Tarifa;
    public decimal CalcularSubtotal() => Servicio.CalcularImporte(Cantidad, TarifaAplicada);
}

public enum EstadoPedido { Recibido, EnProceso, Listo, Entregado }
public sealed class Aviso(string motivo, string destino, string mensaje)
{
    public string Motivo { get; } = motivo;
    public string Destino { get; } = destino;
    public string Mensaje { get; } = mensaje;
    public bool Enviado { get; private set; }
    public bool Vigente { get; private set; } = true;
    public void MarcarEnviado() => Enviado = true;
    internal void Caducar() => Vigente = false;
    internal void Restaurar(bool enviado, bool vigente) => (Enviado, Vigente) = (enviado, vigente);
}

public sealed class Pedido
{
    private readonly List<Aviso> avisos = [];
    public int Numero { get; }
    public Cliente Cliente { get; }
    public IReadOnlyList<DetallePedido> Detalles { get; }
    public DateTime RecibidoEl { get; }
    public DateTime HoraEstimada { get; private set; }
    public DateTime HoraRetiroConfirmada { get; private set; }
    public EstadoPedido Estado { get; private set; }
    public string? MotivoUrgencia { get; private set; }
    public IReadOnlyList<Aviso> Avisos => avisos.AsReadOnly();

    public Pedido(int numero, Cliente cliente, IEnumerable<DetallePedido> detalles,
        DateTime recibidoEl, DateTime estimada, DateTime confirmada)
    {
        Numero = numero;
        Cliente = cliente;
        Detalles = Array.AsReadOnly(detalles.ToArray());
        if (Detalles.Count == 0) throw new ArgumentException("Agrega al menos un servicio.");
        RecibidoEl = recibidoEl;
        HoraEstimada = estimada;
        ValidarHora(confirmada);
        HoraRetiroConfirmada = confirmada;
    }

    public decimal CalcularTotal() => Detalles.Sum(d => d.CalcularSubtotal());
    public void RevisarEstimacion(DateTime nueva) => HoraEstimada = nueva;

    public void MarcarUrgencia(string motivo)
    {
        if (string.IsNullOrWhiteSpace(motivo)) throw new ArgumentException("Indica el motivo de la urgencia.");
        MotivoUrgencia = motivo.Trim();
    }

    public void QuitarUrgencia() => MotivoUrgencia = null;

    internal void Restaurar(EstadoPedido estado, string? urgencia, IEnumerable<Aviso> anteriores)
    {
        Estado = estado;
        MotivoUrgencia = urgencia;
        avisos.AddRange(anteriores);
    }

    private void ValidarHora(DateTime hora)
    {
        if (hora < RecibidoEl) throw new ArgumentException("El retiro debe ser posterior a la recepción.");
    }

    public void ConfirmarHoraRetiro(DateTime nueva)
    {
        if (Estado > EstadoPedido.EnProceso) throw new InvalidOperationException("El pedido ya está listo.");
        ValidarHora(nueva);
        if (nueva == HoraRetiroConfirmada) return;
        HoraRetiroConfirmada = nueva;
        RegistrarAviso("Cambio de hora", $"La nueva hora de retiro de tu pedido n.º {Numero} es el {nueva:dd/MM HH:mm}.");
    }

    public void Iniciar()
    {
        if (Estado != EstadoPedido.Recibido) throw new InvalidOperationException();
        Estado = EstadoPedido.EnProceso;
    }

    public void MarcarListo()
    {
        if (Estado != EstadoPedido.EnProceso) throw new InvalidOperationException();
        Estado = EstadoPedido.Listo;
        RegistrarAviso("Ropa lista", $"Tu pedido n.º {Numero} ya está listo para retirar.");
    }

    public void Entregar()
    {
        if (Estado != EstadoPedido.Listo) throw new InvalidOperationException();
        Estado = EstadoPedido.Entregado;
        CaducarPendientes();
    }

    private void CaducarPendientes()
    {
        foreach (var aviso in avisos.Where(a => !a.Enviado && a.Vigente)) aviso.Caducar();
    }

    private void RegistrarAviso(string motivo, string mensaje)
    {
        CaducarPendientes();
        avisos.Add(new Aviso(motivo, Cliente.Correo, $"Hola, {Cliente.Nombre}. {mensaje}"));
    }
}
