using Lavanderia.Dominio;
using Lavanderia.Infraestructura;
using System.Globalization;
using System.Net.Mail;

namespace Lavanderia.Presentacion;

public sealed partial class FormularioPrincipal : Form
{
    private readonly BaseLavanderia datos;
    private readonly IRepositorioPedidos repositorio;
    private readonly Sesion sesion;
    private readonly INotificador correo;
    private readonly Func<DateTime> reloj;
    private readonly bool turnoDemo;
    private DateTime Ahora => reloj();
    private static readonly TimeZoneInfo SantoDomingo = TimeZoneInfo.FindSystemTimeZoneById("America/Santo_Domingo");
    internal static DateTimeOffset HoraDominicana() => TimeZoneInfo.ConvertTime(DateTimeOffset.Now, SantoDomingo);
    private IEstimadorEntrega Estimador(DateTime ahora) => new EstimadorTurno(ahora.Date, datos.Equipos(), turnoDemo);
    private readonly List<DetallePedido> borrador = [];
    private DateTime? horaEstimada;
    private DateTime? horaConfirmada;
    private const string PaginaConsulta = "Consultar pedidos";
    private const string PaginaRetiros = "Retiros del día";
    private readonly TabControl paginas = new()
    {
        Dock = DockStyle.Fill,
        DrawMode = TabDrawMode.OwnerDrawFixed,
        ItemSize = new Size(0, 42),
        Padding = new Point(20, 6),
        AccessibleName = "Navegación principal"
    };
    private readonly ComboBox buscarCliente = Lista();
    private readonly TextBox nombre = new(), telefono = new(), email = new();
    private readonly ComboBox servicio = Lista();
    private readonly NumericUpDown cantidad = new() { Minimum = 0.01m, Maximum = 999, Value = 1, Width = 82 };
    private readonly Label unidad = Etiqueta(""), total = Etiqueta(""), estimacion = Etiqueta("Sin calcular");
    private readonly DataGridView lineas = Tabla();
    private readonly DateTimePicker retiro = SelectorHora();
    private readonly Button confirmar = Boton("Confirmar hora"), guardar = Boton("Guardar pedido", true);
    private readonly Label estadoRecepcion = Etiqueta("");
    public bool SesionCerrada { get; private set; }
    private static readonly Color Tinta = Color.FromArgb(25, 52, 65);
    private static readonly Color Acento = Color.FromArgb(15, 99, 93);
    private static readonly CultureInfo Cultura = CultureInfo.GetCultureInfo("es-DO");

    public FormularioPrincipal(BaseLavanderia datos, Sesion sesion, Func<DateTime>? reloj = null, INotificador? notificador = null)
    {
        this.datos = datos;
        repositorio = datos;
        this.sesion = sesion;
        correo = notificador ?? new CorreoSmtp();
        this.reloj = reloj ?? (() => HoraDominicana().DateTime);
        turnoDemo = reloj != null;
        Text = "Lavandería · Gestión de pedidos";
        Font = new Font("Segoe UI", 10);
        ForeColor = Tinta;
        BackColor = Color.FromArgb(242, 246, 245);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1120, 730);
        MinimumSize = new Size(840, 600);
        StartPosition = FormStartPosition.CenterScreen;

        var marco = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1 };
        marco.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        marco.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        marco.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        marco.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Controls.Add(marco);
        var cabecera = new Label
        {
            Text = "Lavandería",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(22, 0, 0, 0),
            BackColor = Tinta,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 18)
        };
        marco.Controls.Add(cabecera, 0, 0);
        paginas.Margin = new Padding(14, 8, 14, 0);
        paginas.DrawItem += DibujarOpcionPrincipal;
        paginas.SelectedIndexChanged += (_, _) => paginas.Invalidate();
        paginas.GotFocus += (_, _) => paginas.Invalidate();
        paginas.LostFocus += (_, _) => paginas.Invalidate();
        marco.Controls.Add(paginas, 0, 1);
        var salir = Boton("Cerrar sesión");
        salir.Click += (_, _) => { SesionCerrada = true; Close(); };
        marco.Controls.Add(Fila(Etiqueta($"   {sesion.Usuario} · {sesion.Rol}"), salir), 0, 2);
        CrearRecepcion();
        CrearConsulta();
        CrearTablero();
        if (sesion.Rol == Rol.Administrador) CrearAdministracion();
        paginas.SelectedIndexChanged += (_, _) =>
        {
            switch (paginas.SelectedTab?.Text)
            {
                case "Recibir pedido": CargarCatalogoRecepcion(); break;
                case PaginaConsulta: ActualizarConsulta(); break;
                case PaginaRetiros: ActualizarTablero(); break;
                case "Administración": ActualizarActividadVisible(); break;
            }
        };
        var actualizador = new System.Windows.Forms.Timer { Interval = 60_000 };
        actualizador.Tick += (_, _) => { if (paginas.SelectedTab?.Text == PaginaRetiros) ActualizarTablero(); };
        Disposed += (_, _) => actualizador.Dispose();
        actualizador.Start();
        ReiniciarRecepcion();
    }

    private void DibujarOpcionPrincipal(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool activa = e.Index == paginas.SelectedIndex;
        bool altoContraste = SystemInformation.HighContrast;
        Color fondo = altoContraste
            ? (activa ? SystemColors.Highlight : SystemColors.Control)
            : (activa ? Acento : Color.FromArgb(228, 239, 236));
        Color texto = altoContraste
            ? (activa ? SystemColors.HighlightText : SystemColors.ControlText)
            : (activa ? Color.White : Tinta);
        using var relleno = new SolidBrush(fondo);
        e.Graphics.FillRectangle(relleno, e.Bounds);
        TextRenderer.DrawText(e.Graphics, paginas.TabPages[e.Index].Text, paginas.Font, e.Bounds, texto,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        if (!activa) return;
        using var indicador = new SolidBrush(texto);
        int altura = LogicalToDeviceUnits(3);
        e.Graphics.FillRectangle(indicador, e.Bounds.Left, e.Bounds.Bottom - altura, e.Bounds.Width, altura);
        if (paginas.Focused)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(e.Bounds, -4, -4), texto, fondo);
    }

    private static string Pesos(decimal importe) => "RD$ " + importe.ToString("N2", Cultura);
    private static string Fecha(DateTime fecha) => fecha.ToString("dd/MM/yyyy HH:mm");
    private static ComboBox Lista() => new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private static Label Etiqueta(string texto) => new() { Text = texto, AutoSize = true, Anchor = AnchorStyles.Left };
    private static Label Titulo(string texto) => new()
    {
        Text = texto,
        AutoSize = true,
        ForeColor = Acento,
        Font = new Font("Segoe UI Semibold", 12),
        Margin = new Padding(3, 7, 3, 4)
    };
    private static Button Boton(string texto, bool principal = false) => new()
    {
        Text = texto,
        AutoSize = true,
        FlatStyle = FlatStyle.Flat,
        Padding = new Padding(7, 2, 7, 2),
        BackColor = principal ? Acento : Color.White,
        ForeColor = principal ? Color.White : Tinta,
        Cursor = Cursors.Hand
    };
    private static DateTimePicker SelectorHora() => new()
    {
        Format = DateTimePickerFormat.Custom,
        CustomFormat = "dd/MM/yyyy HH:mm",
        Width = 168,
        ShowUpDown = true
    };
    private static FlowLayoutPanel Fila(params Control[] controles)
    {
        var fila = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
        fila.Controls.AddRange(controles);
        return fila;
    }

    private static DataGridView Tabla() => new()
    {
        Dock = DockStyle.Fill,
        BackgroundColor = Color.White,
        BorderStyle = BorderStyle.FixedSingle,
        AllowUserToAddRows = false,
        AllowUserToDeleteRows = false,
        AllowUserToResizeRows = false,
        ReadOnly = true,
        RowHeadersVisible = false,
        MultiSelect = false,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
        EnableHeadersVisualStyles = false,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        ColumnHeadersHeight = 32,
        ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(228, 239, 236), ForeColor = Tinta },
        DefaultCellStyle = new DataGridViewCellStyle { SelectionBackColor = Color.FromArgb(208, 231, 228), SelectionForeColor = Tinta }
    };

    private static void Columnas(DataGridView tabla, params string[] nombres)
    {
        foreach (string texto in nombres)
        {
            var columna = new DataGridViewTextBoxColumn { HeaderText = texto, SortMode = DataGridViewColumnSortMode.NotSortable };
            tabla.Columns.Add(columna);
        }
    }

    private void AlAbrirFila<T>(DataGridView tabla, Action<T> abrir)
    {
        tabla.CellDoubleClick += (_, e) =>
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || tabla.Rows[e.RowIndex].Tag is not T registro) return;
            // El diálogo o el cambio de pestaña puede volver a seleccionar una celda.
            BeginInvoke(() =>
            {
                if (!IsDisposed && tabla.Visible) abrir(registro);
            });
        };
    }

    private TableLayoutPanel NuevaPagina(string titulo, TabControl? grupo = null)
    {
        var pagina = new TabPage(titulo) { Name = titulo, BackColor = Color.White, AutoScroll = true };
        (grupo ?? paginas).TabPages.Add(pagina);
        var basePagina = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            Padding = new Padding(14, 6, 14, 8),
            MinimumSize = grupo == null ? new Size(760, 580) : new Size(700, 320)
        };
        basePagina.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pagina.Controls.Add(basePagina);
        return basePagina;
    }

    private static void AgregarFila(TableLayoutPanel basePagina, Control control, bool expandir = false)
    {
        int fila = basePagina.RowCount++;
        basePagina.RowStyles.Add(new RowStyle(expandir ? SizeType.Percent : SizeType.AutoSize, expandir ? 100 : 0));
        basePagina.Controls.Add(control, 0, fila);
    }

    private void CrearRecepcion()
    {
        var panel = NuevaPagina("Recibir pedido");
        AgregarFila(panel, Titulo("Cliente y contacto para avisos"));
        buscarCliente.Width = 230;
        nombre.Width = 155; telefono.Width = 125; email.Width = 200;
        AgregarFila(panel, Fila(Etiqueta("Cliente"), buscarCliente));
        AgregarFila(panel, Fila(Etiqueta("Nombre"), nombre, Etiqueta("Teléfono"), telefono, Etiqueta("Correo para avisos"), email));
        buscarCliente.SelectedIndexChanged += (_, _) =>
        {
            var cliente = buscarCliente.SelectedItem as Cliente;
            nombre.Text = cliente?.Nombre ?? ""; telefono.Text = cliente?.Telefono ?? ""; email.Text = cliente?.Correo ?? "";
            nombre.ReadOnly = telefono.ReadOnly = email.ReadOnly = cliente != null;
        };
        buscarCliente.AutoCompleteSource = AutoCompleteSource.ListItems;
        buscarCliente.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        AgregarFila(panel, Titulo("Servicios del pedido"));
        var agregar = Boton("Agregar línea");
        var quitar = Boton("Quitar línea");
        servicio.SelectedIndexChanged += (_, _) =>
        {
            agregar.Enabled = servicio.SelectedItem is Servicio;
            if (servicio.SelectedItem is not Servicio elegido)
            { unidad.Text = "Sin servicios activos"; return; }
            bool piezas = elegido is PlanchadoPorPieza;
            cantidad.Value = 1;
            cantidad.DecimalPlaces = piezas ? 0 : 2;
            cantidad.Minimum = piezas ? 1 : 0.01m;
            cantidad.Increment = piezas ? 1 : 0.25m;
            unidad.Text = $"{elegido.Unidad}   ·   {Pesos(elegido.Tarifa)} por {elegido.Unidad}";
        };
        CargarCatalogoRecepcion();
        agregar.Enabled = servicio.SelectedItem is Servicio;
        AgregarFila(panel, Fila(servicio, Etiqueta("Cantidad"), cantidad, unidad, agregar, quitar));
        Columnas(lineas, "Servicio", "Cantidad", "Unidad", "Tarifa", "Subtotal");
        AgregarFila(panel, lineas, true);
        agregar.Click += (_, _) =>
        {
            if (servicio.SelectedItem is not Servicio elegido) return;
            borrador.Add(new DetallePedido(elegido, cantidad.Value));
            RefrescarLineas();
        };
        quitar.Click += (_, _) =>
        {
            if (lineas.CurrentRow == null) return;
            borrador.RemoveAt(lineas.CurrentRow.Index);
            RefrescarLineas();
        };
        total.Font = new Font("Segoe UI Semibold", 13);
        total.Anchor = AnchorStyles.Right;
        AgregarFila(panel, total);
        AgregarFila(panel, Titulo("Hora de retiro"));
        var calcular = Boton("Calcular estimación");
        AgregarFila(panel, Fila(calcular, estimacion));
        AgregarFila(panel, Fila(Etiqueta("Hora que se comunicará"), retiro, confirmar, guardar));
        AgregarFila(panel, estadoRecepcion);
        calcular.Click += (_, _) =>
        {
            if (borrador.Count == 0) { estadoRecepcion.Text = "Agrega un servicio para calcular la hora."; return; }
            var ahora = Ahora;
            var (hora, impedimento) = Estimador(ahora).Proyectar(borrador, ahora, repositorio.Pedidos());
            if (!hora.HasValue)
            {
                InvalidarEstimacion();
                estadoRecepcion.Text = impedimento;
                return;
            }
            horaEstimada = hora;
            retiro.Value = horaEstimada.Value;
            retiro.Enabled = confirmar.Enabled = true;
            horaConfirmada = null; guardar.Enabled = false;
            estimacion.Text = "Retiro estimado   " + Fecha(horaEstimada.Value);
            estadoRecepcion.Text = "Revisa la hora de retiro y confírmala.";
        };
        retiro.ValueChanged += (_, _) =>
        {
            horaConfirmada = null; guardar.Enabled = false;
            if (horaEstimada.HasValue) estadoRecepcion.Text = "Confirma la nueva hora de retiro.";
        };
        confirmar.Click += (_, _) =>
        {
            if (retiro.Value < Ahora) { estadoRecepcion.Text = "Elige una hora de retiro futura."; return; }
            horaConfirmada = retiro.Value;
            guardar.Enabled = true;
            estadoRecepcion.Text = "Hora confirmada para el cliente   " + Fecha(retiro.Value);
        };
        guardar.Click += (_, _) => GuardarPedido();
    }

    private void CargarCatalogoRecepcion()
    {
        var elegido = (servicio.SelectedItem as Servicio)?.Id;
        var cantidadElegida = cantidad.Value;
        var activos = datos.Catalogo().Where(s => s.Activo).Select(s => s.CrearServicio()).ToArray();
        servicio.Items.Clear();
        servicio.Items.AddRange(activos);
        if (activos.Length > 0)
        {
            int indice = Array.FindIndex(activos, s => s.Id == elegido);
            servicio.SelectedIndex = Math.Max(0, indice);
            if (indice >= 0) cantidad.Value = Math.Clamp(cantidadElegida, cantidad.Minimum, cantidad.Maximum);
        }
        else unidad.Text = "Sin servicios activos";
    }

    private void RefrescarLineas()
    {
        lineas.Rows.Clear();
        foreach (var d in borrador)
            lineas.Rows.Add(d.Servicio.Nombre, d.Cantidad.ToString("0.##"), d.UnidadAplicada, Pesos(d.TarifaAplicada), Pesos(d.CalcularSubtotal()));
        total.Text = "Total   " + Pesos(borrador.Sum(d => d.CalcularSubtotal()));
        InvalidarEstimacion();
    }

    private void InvalidarEstimacion()
    {
        horaEstimada = horaConfirmada = null;
        retiro.Enabled = confirmar.Enabled = guardar.Enabled = false;
        estimacion.Text = "Sin calcular";
        estadoRecepcion.Text = borrador.Count == 0 ? "Agrega los servicios del pedido." : "Calcula la estimación y revisa la hora antes de guardar.";
    }

    private void ReiniciarRecepcion()
    {
        CargarClientesRecepcion();
        borrador.Clear();
        RefrescarLineas();
    }

    private void CargarClientesRecepcion()
    {
        int? id = (buscarCliente.SelectedItem as Cliente)?.Id;
        var clientes = datos.Clientes().ToArray();
        buscarCliente.Items.Clear();
        buscarCliente.Items.Add("Nuevo cliente");
        buscarCliente.Items.AddRange(clientes);
        buscarCliente.SelectedIndex = Array.FindIndex(clientes, c => c.Id == id) + 1;
    }

    private void GuardarPedido()
    {
        if (!horaEstimada.HasValue || !horaConfirmada.HasValue || borrador.Count == 0) return;
        if (nombre.Text.Trim().Length == 0 || !MailAddress.TryCreate(email.Text.Trim(), out var direccion)
            || direccion.Address != email.Text.Trim())
        { estadoRecepcion.Text = "Escribe el nombre del cliente y un correo válido para los avisos."; return; }
        var ahora = Ahora;
        if (horaConfirmada < ahora) { InvalidarEstimacion(); return; }
        var cliente = buscarCliente.SelectedItem as Cliente ?? new Cliente(nombre.Text.Trim(), telefono.Text.Trim(), direccion.Address);
        Pedido pedido;
        try
        {
            pedido = repositorio.CrearPedido(sesion, cliente, borrador, ahora, horaEstimada.Value, horaConfirmada.Value);
        }
        catch (InvalidOperationException ex)
        {
            CargarCatalogoRecepcion();
            InvalidarEstimacion();
            estadoRecepcion.Text = ex.Message;
            return;
        }
        buscarCliente.SelectedIndex = 0;
        ReiniciarRecepcion();
        estadoRecepcion.Text = $"Pedido n.º {pedido.Numero} guardado para {cliente.Nombre}. Retiro confirmado   {Fecha(pedido.HoraRetiroConfirmada)}.";
    }
}
