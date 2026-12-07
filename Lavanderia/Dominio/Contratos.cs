namespace Lavanderia.Dominio;

public interface IEstimadorEntrega
{
    DateTime Estimar(IReadOnlyList<DetallePedido> detalles, DateTime desde, IEnumerable<Pedido> anteriores);
    (DateTime? Hora, string? Impedimento) Proyectar(IReadOnlyList<DetallePedido> detalles,
        DateTime desde, IEnumerable<Pedido> anteriores);
}

public interface IRepositorioPedidos
{
    IReadOnlyList<Pedido> Pedidos();
    Pedido CrearPedido(Sesion actor, Cliente cliente, IReadOnlyList<DetallePedido> detalles,
        DateTime recibido, DateTime estimada, DateTime confirmada);
    Pedido CambiarPedido(Sesion actor, int numero, Action<Pedido> cambio);
    void IntentarAviso(Sesion actor, int numero, INotificador notificador);
    Pedido? BuscarPedidos(int numero);
    IEnumerable<Pedido> BuscarPedidos(string nombre);
}

public interface INotificador
{
    bool Enviar(Aviso aviso);
}
