using Lavanderia.Dominio;
using MySqlConnector;

namespace Lavanderia.Infraestructura;

public sealed partial class BaseLavanderia
{
    public IReadOnlyList<Pedido> Pedidos()
    {
        using var db = Abrir();
        using var tx = db.BeginTransaction();
        return LeerPedidos(tx, null);
    }

    public Pedido? BuscarPedidos(int numero)
    {
        using var db = Abrir();
        using var tx = db.BeginTransaction();
        return LeerPedidos(tx, numero).SingleOrDefault();
    }

    public IEnumerable<Pedido> BuscarPedidos(string nombre) =>
        Pedidos().Where(p => p.Cliente.Nombre.Contains(nombre, StringComparison.CurrentCultureIgnoreCase));

    private static List<Pedido> LeerPedidos(MySqlTransaction tx, int? numero)
    {
        var filtro = ("@numero", (object?)numero);
        var filas = Leer(tx, """
            SELECT p.Numero,p.Recibido,p.Estimada,p.Retiro,p.Estado,p.Urgencia,
            c.Id,c.Nombre,c.Telefono,c.Correo
            FROM Pedidos p JOIN Clientes c ON c.Id=p.ClienteId
            WHERE @numero IS NULL OR p.Numero=@numero ORDER BY p.Numero
            """, r => (Numero: r.GetInt32(0), Recibido: Fecha(r, 1), Estimada: Fecha(r, 2), Retiro: Fecha(r, 3),
                Estado: (EstadoPedido)r.GetInt32(4), Urgencia: Opcional(r, 5),
                Cliente: new Cliente(r.GetString(7), r.GetString(8), r.GetString(9)) { Id = r.GetInt32(6) }), filtro);
        var detalles = Leer(tx, """
            SELECT Pedido,ServicioId,Nombre,Tipo,Cantidad,Tarifa,Unidad FROM Detalles
            WHERE @numero IS NULL OR Pedido=@numero ORDER BY Pedido,Id
            """, r =>
            {
                var servicio = new EntradaCatalogo(r.GetInt32(1), r.GetString(2), (TipoServicio)r.GetInt32(3), Decimal(r, 5), true);
                return (Numero: r.GetInt32(0), Detalle: new DetallePedido(servicio.CrearServicio(), Decimal(r, 4))
                { UnidadAplicada = r.GetString(6) });
            }, filtro).ToLookup(d => d.Numero, d => d.Detalle);
        var avisos = Leer(tx, """
            SELECT Pedido,Motivo,Destino,Mensaje,Enviado,Vigente FROM Avisos
            WHERE @numero IS NULL OR Pedido=@numero ORDER BY Pedido,Orden
            """, r =>
            {
                var aviso = new Aviso(r.GetString(1), r.GetString(2), r.GetString(3));
                aviso.Restaurar(r.GetBoolean(4), r.GetBoolean(5));
                return (Numero: r.GetInt32(0), Aviso: aviso);
            }, filtro).ToLookup(a => a.Numero, a => a.Aviso);
        return filas.Select(fila =>
        {
            var pedido = new Pedido(fila.Numero, fila.Cliente, detalles[fila.Numero], fila.Recibido, fila.Estimada, fila.Retiro);
            pedido.Restaurar(fila.Estado, fila.Urgencia, avisos[fila.Numero]);
            return pedido;
        }).ToList();
    }

    public Pedido CrearPedido(Sesion actor, Cliente cliente, IReadOnlyList<DetallePedido> detalles,
        DateTime recibido, DateTime estimada, DateTime confirmada) => Escribir(tx =>
    {
        ExigirCuentaActiva(tx, actor);
        int clienteId = cliente.Id;
        if (clienteId == 0)
        {
            (string, object?)[] datos = [("@nombre", cliente.Nombre), ("@telefono", cliente.Telefono), ("@correo", cliente.Correo)];
            var encontrado = Escalar(tx, "SELECT Id FROM Clientes WHERE Nombre=@nombre AND Telefono=@telefono AND Correo=@correo LIMIT 1", datos);
            if (encontrado != null) clienteId = Convert.ToInt32(encontrado);
            else
            {
                clienteId = Insertar(tx, "INSERT INTO Clientes(Nombre,Telefono,Correo) VALUES(@nombre,@telefono,@correo)", datos);
                Registrar(tx, actor, "Cliente", $"Cliente {clienteId}", despues: cliente.Nombre);
            }
        }

        int numero = Insertar(tx, """
            INSERT INTO Pedidos(ClienteId,Recibido,Estimada,Retiro,Estado) VALUES(@cliente,@recibido,@estimada,@retiro,0)
            """, ("@cliente", clienteId), ("@recibido", recibido), ("@estimada", estimada), ("@retiro", confirmada));
        var pedido = new Pedido(numero, cliente with { Id = clienteId }, detalles, recibido, estimada, confirmada);
        foreach (var d in pedido.Detalles)
        {
            _ = d.CalcularSubtotal();
            var vigente = Leer(tx, "SELECT Id, Nombre, Tipo, Tarifa, Activo FROM Servicios WHERE Id=@id", LeerServicio,
                ("@id", d.Servicio.Id)).SingleOrDefault();
            if (vigente == null || !vigente.Activo || vigente.Tarifa != d.TarifaAplicada || vigente.Nombre != d.Servicio.Nombre ||
                (vigente.Tipo == TipoServicio.Lavado) != (d.Servicio is LavadoPorLibra))
                throw new InvalidOperationException($"El servicio {d.Servicio.Nombre} cambió. Quita la línea y vuelve a seleccionarla.");
            Ejecutar(tx, """
                INSERT INTO Detalles(Pedido,ServicioId,Nombre,Tipo,Unidad,Cantidad,Tarifa)
                VALUES(@pedido,@servicio,@nombre,@tipo,@unidad,@cantidad,@tarifa)
                """, ("@pedido", numero), ("@servicio", d.Servicio.Id), ("@nombre", d.Servicio.Nombre),
                ("@tipo", vigente.Tipo), ("@unidad", d.UnidadAplicada), ("@cantidad", d.Cantidad), ("@tarifa", d.TarifaAplicada));
        }
        Registrar(tx, actor, "Pedido", $"Pedido {numero}", despues: $"Recibido · retiro {confirmada:dd/MM/yyyy HH:mm}");
        return pedido;
    });

    public Pedido CambiarPedido(Sesion actor, int numero, Action<Pedido> cambio) => Escribir(tx =>
    {
        ExigirCuentaActiva(tx, actor);
        var pedido = LeerPedidos(tx, numero).Single();
        string Describir() => $"{pedido.Estado} · retiro {pedido.HoraRetiroConfirmada:dd/MM/yyyy HH:mm} · estimación {pedido.HoraEstimada:dd/MM/yyyy HH:mm}" +
            (pedido.MotivoUrgencia == null ? "" : $" · urgencia: {pedido.MotivoUrgencia}");
        var antes = Describir();
        cambio(pedido);
        var despues = Describir();
        if (antes != despues) Registrar(tx, actor, "Pedido", $"Pedido {numero}", antes: antes, despues: despues);
        PersistirPedido(tx, pedido);
        return pedido;
    });

    public void IntentarAviso(Sesion actor, int numero, INotificador notificador) => Escribir(tx =>
    {
        ExigirCuentaActiva(tx, actor);
        var pedido = LeerPedidos(tx, numero).Single();
        var aviso = pedido.Avisos.LastOrDefault(a => a.Vigente && !a.Enviado);
        if (aviso == null) return;
        var enviado = notificador.Enviar(aviso);
        if (enviado) aviso.MarcarEnviado();
        PersistirPedido(tx, pedido);
        Registrar(tx, actor, "Aviso", $"Pedido {numero} · {aviso.Motivo}", enviado ? "Enviado" : "Pendiente");
    });

    private static void PersistirPedido(MySqlTransaction tx, Pedido pedido)
    {
        Ejecutar(tx, """
            UPDATE Pedidos SET Estimada=@estimada,Retiro=@retiro,Estado=@estado,Urgencia=@urgencia WHERE Numero=@numero
            """, ("@estimada", pedido.HoraEstimada), ("@retiro", pedido.HoraRetiroConfirmada),
            ("@estado", pedido.Estado), ("@urgencia", pedido.MotivoUrgencia), ("@numero", pedido.Numero));
        for (int i = 0; i < pedido.Avisos.Count; i++)
        {
            var aviso = pedido.Avisos[i];
            Ejecutar(tx, """
                INSERT INTO Avisos(Pedido,Orden,Motivo,Destino,Mensaje,Enviado,Vigente)
                VALUES(@pedido,@orden,@motivo,@destino,@mensaje,@enviado,@vigente)
                ON DUPLICATE KEY UPDATE Enviado=@enviado,Vigente=@vigente
                """, ("@pedido", pedido.Numero), ("@orden", i), ("@motivo", aviso.Motivo),
                ("@destino", aviso.Destino), ("@mensaje", aviso.Mensaje), ("@enviado", aviso.Enviado), ("@vigente", aviso.Vigente));
        }
    }
}

