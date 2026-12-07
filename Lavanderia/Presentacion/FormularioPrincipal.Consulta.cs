using Lavanderia.Dominio;
using Lavanderia.Infraestructura;

namespace Lavanderia.Presentacion;

public sealed partial class FormularioPrincipal
{
    private readonly TextBox busqueda = new() { Width = 225, PlaceholderText = "Número o nombre del cliente" };
    private readonly ComboBox filtro = Lista();
    private readonly DataGridView resultados = Tabla();
    private readonly Label resumen = Etiqueta(""), horas = Etiqueta(""), mensajeConsulta = Etiqueta("");
    private readonly ListBox historial = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly ListBox serviciosConsulta = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
    private readonly DateTimePicker nuevaHora = SelectorHora();
    private readonly Button actualizarHora = Boton("Confirmar cambio y avisar"), recalcular = Boton("Recalcular estimación");
    private readonly Button avanzar = Boton("Iniciar trabajo", true), reintentar = Boton("Reintentar aviso");
    private readonly Button urgencia = Boton("Marcar urgencia"), factura = Boton("Facturación"),
        editarCliente = Boton("Editar cliente");
    private bool enviandoAviso;
    private bool actualizandoResultados, detallePendiente;
    private Pedido? Seleccionado => resultados.CurrentRow?.Tag as Pedido;
    private static string TextoEstado(EstadoPedido estado) => estado switch
    {
        EstadoPedido.EnProceso => "En proceso",
        EstadoPedido.Listo => "Listo para retirar",
        EstadoPedido.Entregado => "Entregado",
        _ => "Recibido"
    };

    private void CrearConsulta()
    {
        var panel = NuevaPagina(PaginaConsulta);
        AgregarFila(panel, Titulo("Buscar pedidos"));
        filtro.Width = 160;
        filtro.Items.Add("Todos los estados");
        filtro.Items.AddRange(Enum.GetValues<EstadoPedido>().Select(TextoEstado).ToArray());
        filtro.SelectedIndex = 0;
        AgregarFila(panel, Fila(Etiqueta("Buscar"), busqueda, Etiqueta("Estado"), filtro));
        Columnas(resultados, "Pedido", "Cliente", "Estado", "Retiro confirmado");
        AgregarFila(panel, resultados, true);
        AgregarFila(panel, Titulo("Detalle del pedido"));
        AgregarFila(panel, resumen);
        factura.Visible = sesion.Rol == Rol.Registro;
        AgregarFila(panel, Fila(avanzar, factura));
        AgregarFila(panel, mensajeConsulta);
        var detalle = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 5), AccessibleName = "Detalle del pedido" };
        AgregarFila(panel, detalle, true);
        var general = SeccionDetalle(detalle, "Resumen");
        AgregarFila(general, horas);
        AgregarFila(general, Fila(recalcular, Etiqueta("Nuevo retiro"), nuevaHora, actualizarHora));
        AgregarFila(general, Fila(editarCliente, urgencia));
        AgregarFila(SeccionDetalle(detalle, "Servicios"), serviciosConsulta, true);
        var avisos = SeccionDetalle(detalle, "Avisos");
        AgregarFila(avisos, Fila(reintentar));
        AgregarFila(avisos, historial, true);

        busqueda.TextChanged += (_, _) => ActualizarConsulta();
        filtro.SelectedIndexChanged += (_, _) => ActualizarConsulta();
        resultados.CurrentCellChanged += (_, _) => ProgramarDetalle();
        recalcular.Click += (_, _) =>
        {
            if (Seleccionado is not { Estado: EstadoPedido.Recibido } pedido) return;
            var ahora = Ahora;
            var previos = repositorio.Pedidos().Where(p => p.Numero < pedido.Numero);
            var (hora, impedimento) = Estimador(ahora).Proyectar(pedido.Detalles, ahora, previos);
            if (!hora.HasValue) { mensajeConsulta.Text = impedimento; return; }
            if (CambiarDesdeConsulta(pedido.Numero, p => p.RevisarEstimacion(hora.Value)) == null) return;
            ActualizarConsulta(pedido.Numero);
            nuevaHora.Value = hora.Value;
            mensajeConsulta.Text = "Estimación revisada. Puedes confirmar el cambio si corresponde avisar al cliente.";
        };
        actualizarHora.Click += (_, _) =>
        {
            if (Seleccionado is not { } pedido) return;
            if (nuevaHora.Value <= Ahora) { mensajeConsulta.Text = "Indica una hora de retiro futura."; return; }
            if (nuevaHora.Value == pedido.HoraRetiroConfirmada) { mensajeConsulta.Text = "Elige una hora distinta a la ya confirmada."; return; }
            if (CambiarDesdeConsulta(pedido.Numero, p => p.ConfirmarHoraRetiro(nuevaHora.Value)) == null) return;
            EnviarAviso(pedido.Numero);
        };
        avanzar.Click += (_, _) =>
        {
            if (Seleccionado is not { } pedido) return;
            var cambiado = CambiarDesdeConsulta(pedido.Numero, p =>
            {
                if (p.Estado != pedido.Estado) return;
                switch (p.Estado)
                {
                    case EstadoPedido.Recibido: p.Iniciar(); break;
                    case EstadoPedido.EnProceso: p.MarcarListo(); break;
                    case EstadoPedido.Listo: p.Entregar(); break;
                }
            });
            if (cambiado == null) return;
            if (borrador.Count > 0) InvalidarEstimacion();
            if (cambiado.Estado == EstadoPedido.Listo) EnviarAviso(pedido.Numero);
            else ActualizarConsulta(pedido.Numero);
        };
        reintentar.Click += (_, _) =>
        {
            if (Seleccionado is not { } pedido) return;
            EnviarAviso(pedido.Numero);
        };
        urgencia.Click += (_, _) => CambiarUrgencia();
        editarCliente.Click += (_, _) => EditarClienteSeleccionado();
        factura.Click += (_, _) => { if (Seleccionado is { } pedido) MostrarDocumentos(pedido); };
    }

    private static TableLayoutPanel SeccionDetalle(TabControl tabs, string titulo)
    {
        var pagina = new TabPage(titulo) { AutoScroll = true, BackColor = Color.White };
        var panel = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(8) };
        pagina.Controls.Add(panel);
        tabs.TabPages.Add(pagina);
        return panel;
    }

    private Pedido? CambiarDesdeConsulta(int numero, Action<Pedido> cambio)
    {
        try { return repositorio.CambiarPedido(sesion, numero, cambio); }
        catch (CuentaInactivaException ex)
        {
            mensajeConsulta.Text = ex.Message;
            return null;
        }
    }

    private void EnviarAviso(int numero)
    {
        if (enviandoAviso) return;
        enviandoAviso = true;
        ActualizarConsulta(numero);
        _ = EjecutarEnvio();

        async Task EjecutarEnvio()
        {
            string? error = null;
            try { await Task.Run(() => repositorio.IntentarAviso(sesion, numero, correo)).ConfigureAwait(false); }
            catch (MySqlConnector.MySqlException) { error = "No se pudo confirmar el aviso en MySQL."; }
            catch (CuentaInactivaException ex) { error = ex.Message; }
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    enviandoAviso = false;
                    try { ActualizarConsulta(Seleccionado?.Numero ?? numero); }
                    catch (MySqlConnector.MySqlException) { error = "No se pudo confirmar el aviso en MySQL."; }
                    if (error != null) mensajeConsulta.Text = error;
                });
            }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
        }
    }

    private void CambiarUrgencia()
    {
        if (Seleccionado is not { Estado: < EstadoPedido.Listo } pedido) return;
        if (pedido.MotivoUrgencia != null)
        {
            if (CambiarDesdeConsulta(pedido.Numero, p => p.QuitarUrgencia()) == null) return;
            ActualizarConsulta(pedido.Numero);
            return;
        }
        var motivo = new TextBox { MaxLength = 240, Width = 350 };
        using var dialogo = new DialogoDatos("Marcar urgencia", [("Motivo", motivo)], "Guardar", () =>
            repositorio.CambiarPedido(sesion, pedido.Numero, p => p.MarcarUrgencia(motivo.Text)));
        if (dialogo.ShowDialog(this) == DialogResult.OK) ActualizarConsulta(pedido.Numero);
    }

    private void EditarClienteSeleccionado()
    {
        if (Seleccionado is not { } pedido) return;
        var cliente = pedido.Cliente;
        var nombre = new TextBox { Text = cliente.Nombre, Width = 300 };
        var telefono = new TextBox { Text = cliente.Telefono, Width = 300 };
        var correo = new TextBox { Text = cliente.Correo, Width = 300 };
        using var dialogo = new DialogoDatos("Editar cliente",
            [("Nombre", nombre), ("Teléfono", telefono), ("Correo", correo)], "Guardar", () =>
            {
                var direccion = correo.Text.Trim();
                if (string.IsNullOrWhiteSpace(nombre.Text) ||
                    !System.Net.Mail.MailAddress.TryCreate(direccion, out var validada) || validada.Address != direccion)
                    throw new ArgumentException("Escribe un nombre y un correo válido.");
                datos.ActualizarCliente(sesion, cliente with
                {
                    Nombre = nombre.Text.Trim(),
                    Telefono = telefono.Text.Trim(),
                    Correo = direccion
                });
            });
        if (dialogo.ShowDialog(this) != DialogResult.OK) return;
        CargarClientesRecepcion();
        ActualizarConsulta(pedido.Numero);
    }

    private static string EstadoAviso(Aviso? aviso)
    {
        if (aviso == null) return "Sin avisos";
        if (aviso.Enviado) return "Enviado";
        return aviso.Vigente ? "Aviso pendiente" : "Sin vigencia";
    }

    private void ActualizarConsulta(int? numero = null)
    {
        numero ??= Seleccionado?.Numero;
        string consulta = busqueda.Text.Trim();
        IEnumerable<Pedido> pedidos = int.TryParse(consulta, out int buscado)
            ? repositorio.BuscarPedidos(buscado) is { } encontrado ? [encontrado] : []
            : repositorio.BuscarPedidos(consulta);
        if (filtro.SelectedIndex > 0)
            pedidos = pedidos.Where(p => (int)p.Estado == filtro.SelectedIndex - 1);
        actualizandoResultados = true;
        try
        {
            resultados.Rows.Clear();
            DataGridViewRow? destino = null;
            foreach (var p in pedidos.OrderByDescending(p => p.Numero))
            {
                int i = resultados.Rows.Add(p.Numero, p.Cliente.Nombre, TextoEstado(p.Estado), Fecha(p.HoraRetiroConfirmada));
                var fila = resultados.Rows[i];
                fila.Tag = p;
                if (numero == p.Numero) destino = fila;
            }
            if (resultados.Rows.Count > 0) resultados.CurrentCell = (destino ?? resultados.Rows[0]).Cells[0];
        }
        finally { actualizandoResultados = false; }
        detallePendiente = false;
        MostrarDetalle();
    }

    private void ProgramarDetalle()
    {
        if (actualizandoResultados || detallePendiente || !IsHandleCreated) return;
        detallePendiente = true;
        BeginInvoke(() =>
        {
            if (!detallePendiente) return;
            detallePendiente = false;
            if (resultados.Visible) MostrarDetalle();
        });
    }

    private void MostrarDetalle()
    {
        var pedido = Seleccionado;
        bool editable = pedido != null && pedido.Estado <= EstadoPedido.EnProceso;
        nuevaHora.Enabled = editable;
        actualizarHora.Enabled = editable && !enviandoAviso;
        recalcular.Enabled = pedido?.Estado == EstadoPedido.Recibido;
        avanzar.Enabled = !enviandoAviso && pedido != null && pedido.Estado != EstadoPedido.Entregado;
        factura.Enabled = pedido != null && sesion.Rol == Rol.Registro;
        editarCliente.Enabled = pedido != null;
        urgencia.Enabled = editable;
        urgencia.Text = pedido?.MotivoUrgencia == null ? "Marcar urgencia" : "Quitar urgencia";
        reintentar.Enabled = !enviandoAviso && pedido?.Avisos.Any(a => a.Vigente && !a.Enviado) == true;
        serviciosConsulta.Items.Clear();
        historial.Items.Clear();
        mensajeConsulta.Text = "";
        horas.Text = "";
        resumen.Text = "Sin pedidos para esta búsqueda.";
        avanzar.Text = "Iniciar trabajo";
        if (pedido == null) return;
        resumen.Text = $"N.º {pedido.Numero}   ·   {pedido.Cliente.Nombre}   ·   {TextoEstado(pedido.Estado)}   ·   Total {Pesos(pedido.CalcularTotal())}";
        foreach (var d in pedido.Detalles)
            serviciosConsulta.Items.Add($"{d.Servicio.Nombre}   ·   {d.Cantidad:0.##} {d.UnidadAplicada} × {Pesos(d.TarifaAplicada)}   =   {Pesos(d.CalcularSubtotal())}");
        horas.Text = $"Retiro estimado   {Fecha(pedido.HoraEstimada)}      |      Retiro confirmado   {Fecha(pedido.HoraRetiroConfirmada)}";
        nuevaHora.Value = pedido.HoraRetiroConfirmada;
        avanzar.Text = pedido.Estado switch
        {
            EstadoPedido.EnProceso => "Marcar listo para retirar",
            EstadoPedido.Listo => "Registrar entrega",
            EstadoPedido.Entregado => "Entregado",
            _ => "Iniciar trabajo"
        };
        foreach (var aviso in pedido.Avisos.Reverse())
            historial.Items.Add($"{EstadoAviso(aviso)}   ·   {aviso.Destino}   ·   {aviso.Mensaje}");
        if (enviandoAviso) mensajeConsulta.Text = "Enviando aviso…";
        else if (reintentar.Enabled) mensajeConsulta.Text = $"{TextoEstado(pedido.Estado)} · Aviso pendiente";
        else if (pedido.MotivoUrgencia != null) mensajeConsulta.Text = $"Urgente · {pedido.MotivoUrgencia}";
    }
}
