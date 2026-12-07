using Lavanderia.Dominio;
using MySqlConnector;

namespace Lavanderia.Presentacion;

public sealed partial class FormularioPrincipal
{
    private readonly DataGridView cola = Tabla(), listos = Tabla(), bitacora = Tabla();
    private readonly CheckBox incluirFuturos = new() { Text = "Incluir retiros futuros", AutoSize = true, Checked = true };
    private readonly Label pendientesRetiros = Titulo("Por preparar"), listosRetiros = Titulo("Listos para retirar");
    private readonly DateTimePicker fechaActividad = new() { Format = DateTimePickerFormat.Short, ShowCheckBox = true, Width = 150 };
    private readonly TextBox usuarioActividad = new() { Width = 155, PlaceholderText = "Usuario" };
    private readonly ComboBox tipoActividad = Lista();
    private TabControl? paginasAdministracion;

    private void ActualizarActividadVisible()
    {
        if (paginasAdministracion?.SelectedTab?.Text == "Actividad") ActualizarActividad();
    }

    private void CrearTablero()
    {
        var panel = NuevaPagina(PaginaRetiros);
        Columnas(cola, "Pedido", "Cliente", "Estado", "Retiro acordado", "Proyección", "Prioridad", "Motivo");
        Columnas(listos, "Pedido", "Cliente", "Retiro acordado", "Aviso");
        var actualizar = Boton("Actualizar tablero");
        actualizar.Click += (_, _) => ActualizarTablero();
        incluirFuturos.CheckedChanged += (_, _) => ActualizarTablero();
        var abrirPendiente = Boton("Abrir pedido pendiente");
        abrirPendiente.Click += (_, _) => { if (cola.CurrentRow?.Tag is int numero) AbrirDesdeTablero(numero); };
        var abrirListo = Boton("Abrir pedido listo");
        abrirListo.Click += (_, _) => { if (listos.CurrentRow?.Tag is int numero) AbrirDesdeTablero(numero); };
        AlAbrirFila<int>(cola, AbrirDesdeTablero);
        AlAbrirFila<int>(listos, AbrirDesdeTablero);
        AgregarFila(panel, Fila(actualizar, incluirFuturos));
        AgregarFila(panel, pendientesRetiros);
        AgregarFila(panel, cola, true);
        AgregarFila(panel, listosRetiros);
        AgregarFila(panel, listos, true);
        AgregarFila(panel, Fila(abrirPendiente, abrirListo));
    }

    private void AbrirDesdeTablero(int numero)
    {
        paginas.SelectTab(PaginaConsulta);
        filtro.SelectedIndex = 0;
        busqueda.Text = numero.ToString();
        ActualizarConsulta(numero);
    }

    private void ActualizarTablero()
    {
        var ahora = Ahora;
        var pedidos = repositorio.Pedidos();
        var estimador = Estimador(ahora);
        var pendientes = TableroRetiros.Ordenar(pedidos, ahora, p =>
            estimador.Proyectar(p.Detalles, ahora, pedidos.Where(anterior => anterior.Numero < p.Numero)), incluirFuturos.Checked);
        var pendienteSeleccionado = cola.CurrentRow?.Tag;
        var listoSeleccionado = listos.CurrentRow?.Tag;
        cola.Rows.Clear();
        foreach (var fila in pendientes)
        {
            var p = fila.Pedido;
            string prioridad = fila.Prioridad == Prioridad.EnRiesgo ? "En riesgo" : fila.Prioridad.ToString();
            var indice = cola.Rows.Add(p.Numero, p.Cliente.Nombre, TextoEstado(p.Estado), Fecha(p.HoraRetiroConfirmada),
                fila.Proyeccion is { } hora ? Fecha(hora) : "Sin estimación", prioridad, fila.Motivo);
            cola.Rows[indice].Tag = p.Numero;
            cola.Rows[indice].Cells[5].Style.ForeColor = fila.Prioridad switch
            {
                Prioridad.Vencido => Color.Firebrick,
                Prioridad.EnRiesgo => Color.SaddleBrown,
                Prioridad.Urgente => Color.DarkSlateBlue,
                _ => Tinta
            };
        }
        listos.Rows.Clear();
        foreach (var p in pedidos.Where(p => p.Estado == EstadoPedido.Listo &&
                     (incluirFuturos.Checked || p.HoraRetiroConfirmada.Date <= ahora.Date))
                     .OrderBy(p => p.HoraRetiroConfirmada).ThenBy(p => p.Numero))
            listos.Rows[listos.Rows.Add(p.Numero, p.Cliente.Nombre, Fecha(p.HoraRetiroConfirmada),
                EstadoAviso(p.Avisos.LastOrDefault()))].Tag = p.Numero;
        SeleccionarPedido(cola, pendienteSeleccionado);
        SeleccionarPedido(listos, listoSeleccionado);
        pendientesRetiros.Text = cola.Rows.Count == 0 ? "Por preparar · Sin pedidos" : $"Por preparar · {cola.Rows.Count}";
        listosRetiros.Text = listos.Rows.Count == 0 ? "Listos para retirar · Sin pedidos" : $"Listos para retirar · {listos.Rows.Count}";

        static void SeleccionarPedido(DataGridView tabla, object? anterior)
        {
            if (tabla.Rows.Count == 0) return;
            var fila = tabla.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => Equals(r.Tag, anterior)) ?? tabla.Rows[0];
            tabla.CurrentCell = fila.Cells[0];
        }
    }

    private void CrearAdministracion()
    {
        var principal = NuevaPagina("Administración");
        paginasAdministracion = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(14, 5),
            AccessibleName = "Navegación de administración"
        };
        AgregarFila(principal, paginasAdministracion, true);
        CrearCuentas(paginasAdministracion);
        CrearCatalogo(paginasAdministracion);
        CrearEquipos(paginasAdministracion);
        CrearActividad(paginasAdministracion);
        paginasAdministracion.SelectedIndexChanged += (_, _) => ActualizarActividadVisible();
    }

    private void CrearCuentas(TabControl grupo)
    {
        var panel = NuevaPagina("Cuentas y facturación", grupo);
        var tabla = Tabla();
        Columnas(tabla, "Usuario", "Rol");
        var crear = Boton("Crear cuenta de empleado", true);
        var editar = Boton("Editar cuenta");
        var eliminar = Boton("Eliminar cuenta");
        eliminar.Click += (_, _) =>
        {
            if (tabla.CurrentRow?.Tag is not CuentaOperativa cuenta) return;
            if (MessageBox.Show(this, $"¿Eliminar la cuenta «{cuenta.Usuario}»? Se bloqueará su acceso y se conservará su actividad.",
                "Eliminar cuenta", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try
            {
                datos.EliminarEmpleado(sesion, cuenta.Id);
                Cargar();
            }
            catch (Exception ex) when (ex is MySqlException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex is MySqlException ? "No se pudo completar la operación en MySQL." : ex.Message,
                    "Cuentas", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };
        var fiscal = Boton("Datos del negocio");
        fiscal.Click += (_, _) => ConfigurarFacturacion();
        crear.Click += (_, _) => Cambiar(null);
        editar.Click += (_, _) => { if (tabla.CurrentRow?.Tag is CuentaOperativa cuenta) Cambiar(cuenta); };
        AlAbrirFila<CuentaOperativa>(tabla, Cambiar);
        tabla.CurrentCellChanged += (_, _) => editar.Enabled = eliminar.Enabled = tabla.CurrentRow?.Tag is CuentaOperativa;
        AgregarFila(panel, Fila(crear, editar, eliminar, fiscal));
        AgregarFila(panel, tabla, true);
        Cargar();

        void Cargar(int? id = null)
        {
            tabla.Rows.Clear();
            DataGridViewRow? seleccion = null;
            foreach (var cuenta in datos.ConsultarEmpleados(sesion))
            {
                var fila = tabla.Rows[tabla.Rows.Add(cuenta.Usuario, cuenta.Rol)];
                fila.Tag = cuenta;
                if (cuenta.Id == id) seleccion = fila;
            }
            if (tabla.Rows.Count > 0) tabla.CurrentCell = (seleccion ?? tabla.Rows[0]).Cells[0];
            editar.Enabled = eliminar.Enabled = tabla.CurrentRow?.Tag is CuentaOperativa;
        }

        void Cambiar(CuentaOperativa? cuenta)
        {
            var nombre = new TextBox { Text = cuenta?.Usuario ?? "", Width = 260, MaxLength = 40 };
            var rol = Lista();
            rol.Width = 260;
            rol.Items.AddRange(["Empleado", "Registro · Puede emitir y enviar documentos"]);
            rol.SelectedIndex = cuenta?.Rol == Rol.Registro ? 1 : 0;
            var clave = new TextBox { Width = 260, UseSystemPasswordChar = true, MaxLength = 256 };
            var repetir = new TextBox { Width = 260, UseSystemPasswordChar = true, MaxLength = 256 };
            var campos = new List<(string, Control)>
            {
                ("Usuario", nombre), (cuenta == null ? "Contraseña" : "Nueva contraseña (opcional)", clave),
                ("Repetir contraseña", repetir)
            };
            if (cuenta != null) campos.Insert(1, ("Rol", rol));
            int? id = cuenta?.Id;
            using var dialogo = new DialogoDatos(cuenta == null ? "Crear cuenta de empleado" : "Editar cuenta",
                campos.ToArray(), "Guardar", () =>
                {
                    if (clave.Text != repetir.Text) throw new ArgumentException("Las contraseñas deben coincidir.");
                    if (cuenta == null) id = datos.CrearEmpleado(sesion, nombre.Text, clave.Text).Id;
                    else datos.ActualizarEmpleado(sesion, cuenta with
                    {
                        Usuario = nombre.Text,
                        Rol = rol.SelectedIndex == 1 ? Rol.Registro : Rol.Empleado
                    }, clave.Text.Length == 0 ? null : clave.Text);
                });
            if (dialogo.ShowDialog(this) == DialogResult.OK) Cargar(id);
        }
    }

    private void CrearCatalogo(TabControl grupo)
    {
        var panel = NuevaPagina("Catálogo de servicios", grupo);
        var tabla = Tabla();
        Columnas(tabla, "Nombre", "Tipo", "Tarifa", "Estado");
        void Cargar()
        {
            tabla.Rows.Clear();
            foreach (var s in datos.Catalogo())
                tabla.Rows[tabla.Rows.Add(s.Nombre, TipoTexto(s.Tipo), Pesos(s.Tarifa), s.Activo ? "Activo" : "Inactivo")].Tag = s;
        }
        var nuevo = Boton("Nuevo servicio", true);
        var editar = Boton("Editar servicio");
        nuevo.Click += (_, _) => { if (EditarServicio(null)) Cargar(); };
        editar.Click += (_, _) => { if (tabla.CurrentRow?.Tag is EntradaCatalogo s && EditarServicio(s)) Cargar(); };
        AlAbrirFila<EntradaCatalogo>(tabla, s => { if (EditarServicio(s)) Cargar(); });
        AgregarFila(panel, Fila(nuevo, editar));
        AgregarFila(panel, tabla, true);
        Cargar();
    }

    private static string TipoTexto(TipoServicio tipo) => tipo == TipoServicio.Lavado ? "Lavado por libra" : "Planchado por pieza";

    private bool EditarServicio(EntradaCatalogo? actual)
    {
        var nombre = new TextBox { Text = actual?.Nombre ?? "", MaxLength = 80, Width = 300 };
        var tipo = Lista();
        tipo.Width = 230;
        tipo.Items.AddRange(Enum.GetValues<TipoServicio>().Select(TipoTexto).ToArray());
        tipo.SelectedIndex = (int)(actual?.Tipo ?? TipoServicio.Lavado);
        tipo.Enabled = actual == null;
        var tarifa = new NumericUpDown { DecimalPlaces = 2, Minimum = 0.01m, Maximum = 999999m, Value = actual?.Tarifa ?? 35m };
        var activo = new CheckBox { Checked = actual?.Activo ?? true, Text = "Disponible en recepción", AutoSize = true };
        using var dialogo = new DialogoDatos(actual == null ? "Nuevo servicio" : "Editar servicio",
            [("Nombre", nombre), ("Tipo", tipo), ("Tarifa RD$", tarifa), ("Estado", activo)], "Guardar", () =>
            {
                datos.GuardarServicio(sesion, new(actual?.Id ?? 0, nombre.Text, (TipoServicio)tipo.SelectedIndex,
                    tarifa.Value, activo.Checked));
                CargarCatalogoRecepcion();
            });
        return dialogo.ShowDialog(this) == DialogResult.OK;
    }

    private void CrearEquipos(TabControl grupo)
    {
        var panel = NuevaPagina("Equipos", grupo);
        var tabla = new ListView
        {
            View = View.Details,
            Dock = DockStyle.Fill,
            FullRowSelect = true,
            MultiSelect = false,
            HideSelection = false,
            AccessibleName = "Equipos registrados"
        };
        tabla.Columns.Add("Equipo", 260);
        tabla.Columns.Add("Tipo", 130);
        tabla.Columns.Add("Estado", 170);
        var agregar = Boton("Registrar equipo", true);
        var estadoEquipo = Boton("Marcar fuera de servicio");
        var eliminar = Boton("Eliminar equipo");
        Equipo? Seleccion() => tabla.SelectedItems.Count == 0 ? null : tabla.SelectedItems[0].Tag as Equipo;

        void Acciones()
        {
            var equipo = Seleccion();
            eliminar.Enabled = estadoEquipo.Enabled = equipo != null;
            estadoEquipo.Text = equipo?.Disponible == false ? "Marcar disponible" : "Marcar fuera de servicio";
        }

        void Cargar()
        {
            var equipos = datos.Equipos();
            var id = Seleccion()?.Id;
            ListViewItem? seleccion = null;
            tabla.BeginUpdate();
            try
            {
                tabla.Items.Clear();
                foreach (var equipo in equipos)
                {
                    var fila = new ListViewItem(new[] { equipo.Nombre, equipo.Tipo.ToString(),
                        equipo.Disponible ? "Disponible" : "Fuera de servicio" })
                    { Tag = equipo };
                    tabla.Items.Add(fila);
                    if (equipo.Id == id || seleccion == null) seleccion = fila;
                }
            }
            finally { tabla.EndUpdate(); }
            if (seleccion != null) seleccion.Selected = true;
            Acciones();
        }
        estadoEquipo.Click += (_, _) =>
        {
            if (Seleccion() is not Equipo equipo) return;
            try { datos.CambiarEquipo(sesion, equipo.Id, !equipo.Disponible); }
            catch (Exception ex) when (ex is MySqlException or ArgumentException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, ex is MySqlException ? "No se pudo actualizar el estado en MySQL." : ex.Message,
                    "Equipos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ActualizarLista();
        };
        agregar.Click += (_, _) =>
        {
            var nombre = new TextBox { Width = 245, MaxLength = 80 };
            var tipo = Lista();
            tipo.Width = 145;
            tipo.Items.AddRange(["Lavadora", "Secadora"]);
            tipo.SelectedIndex = 0;
            var estado = new CheckBox { Checked = true, Text = "Disponible", AutoSize = true };
            using var dialogo = new DialogoDatos("Registrar equipo",
                [("Nombre", nombre), ("Tipo", tipo), ("Estado", estado)], "Guardar", () =>
                {
                    try { datos.CrearEquipo(sesion, nombre.Text, (TipoEquipo)tipo.SelectedIndex, estado.Checked); }
                    catch (MySqlException ex) { throw new InvalidOperationException("No se pudo registrar el equipo en MySQL.", ex); }
                });
            if (dialogo.ShowDialog(this) != DialogResult.OK) return;
            ActualizarLista();
        };
        eliminar.Click += (_, _) =>
        {
            if (Seleccion() is not Equipo equipo ||
                MessageBox.Show(this, $"¿Eliminar «{equipo.Nombre}» de la lista de equipos?", "Eliminar equipo",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { datos.EliminarEquipo(sesion, equipo.Id); }
            catch (Exception ex) when (ex is MySqlException or UnauthorizedAccessException)
            {
                var mensaje = ex is UnauthorizedAccessException ? ex.Message : "No se pudo eliminar el equipo en MySQL.";
                MessageBox.Show(this, mensaje, "Equipos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            ActualizarLista();
        };
        void ActualizarLista()
        {
            InvalidarEstimacion();
            try { Cargar(); }
            catch (MySqlException)
            {
                MessageBox.Show(this, "Se guardó el cambio, pero no se pudo recargar la lista de equipos.",
                    "Equipos", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        tabla.SelectedIndexChanged += (_, _) => Acciones();
        tabla.HandleCreated += (_, _) => tabla.BeginInvoke(Acciones);
        AgregarFila(panel, Fila(agregar, estadoEquipo, eliminar));
        AgregarFila(panel, tabla, true);
        Cargar();
    }

    private void CrearActividad(TabControl grupo)
    {
        var panel = NuevaPagina("Actividad", grupo);
        Columnas(bitacora, "Fecha y hora", "Usuario", "Acción", "Registro", "Resultado", "Antes", "Después");
        fechaActividad.Checked = false;
        tipoActividad.Width = 160;
        tipoActividad.Items.AddRange(["Todas", "Cliente", "Pedido", "Catálogo", "Equipo", "Cuenta", "Aviso", "Factura"]);
        tipoActividad.SelectedIndex = 0;
        var filtrar = Boton("Filtrar");
        filtrar.Click += (_, _) => ActualizarActividad();
        AgregarFila(panel, Fila(Etiqueta("Fecha"), fechaActividad, usuarioActividad, tipoActividad, filtrar));
        AgregarFila(panel, bitacora, true);
    }

    private void ActualizarActividad()
    {
        var actividad = datos.ConsultarActividad(sesion, fechaActividad.Checked ? fechaActividad.Value.Date : null,
            usuarioActividad.Text, tipoActividad.SelectedIndex > 0 ? tipoActividad.Text : "");
        bitacora.Rows.Clear();
        foreach (var a in actividad)
            bitacora.Rows.Add(Fecha(a.Fecha.DateTime), a.Usuario, a.Tipo, a.Registro, a.Resultado,
                a.Antes ?? "", a.Despues ?? "");
    }
}

