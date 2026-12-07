using Lavanderia.Dominio;
using Lavanderia.Infraestructura;
using MySqlConnector;
using PdfSharp.Pdf.IO;
using System.Diagnostics;
using System.Drawing.Printing;
using System.Net.Mail;
using System.Xml;

namespace Lavanderia.Presentacion;

public sealed partial class FormularioPrincipal
{
    private void ConfigurarFacturacion()
    {
        var actual = datos.ConsultarPerfilNegocio() ?? new PerfilNegocio("", "", "", "", "");
        static TextBox Campo(string valor, int maximo) => new() { Text = valor, MaxLength = maximo, Width = 310 };
        var nombre = Campo(actual.Nombre, 150);
        var rnc = Campo(actual.Rnc, 11);
        var direccion = Campo(actual.Direccion, 150);
        var telefono = Campo(actual.Telefono, 40);
        var correoNegocio = Campo(actual.Correo, 150);
        using var ventana = new DialogoDatos("Datos del negocio",
            [("Razón social", nombre), ("RNC o cédula", rnc), ("Dirección", direccion), ("Teléfono", telefono), ("Correo", correoNegocio)],
            "Guardar", () => datos.GuardarPerfilNegocio(sesion,
                new(nombre.Text.Trim(), rnc.Text.Trim(), direccion.Text.Trim(), telefono.Text.Trim(), correoNegocio.Text.Trim())));
        ventana.ShowDialog(this);
    }

    private void MostrarDocumentos(Pedido pedido) => GestionarDocumento(this, () =>
    {
        var fiscal = datos.ConsultarComprobante(sesion, pedido.Numero);
        using var ventana = new Form
        {
            Text = $"Facturación · Pedido {pedido.Numero}",
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(740, 335),
            MinimumSize = new Size(730, 340),
            Font = Font
        };
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(18), AutoScroll = true };
        DocumentoServicios Comercial() => new(datos.GenerarDetalle(sesion, pedido.Numero));
        var verDetalle = Boton("Vista previa");
        var imprimirDetalle = Boton("Imprimir");
        var guardarDetalle = Boton("Guardar PDF");
        var enviarDetalle = Boton("Enviar PDF por correo", true);
        verDetalle.Click += (_, _) => GestionarDocumento(ventana, () => VerDetalle(ventana, Comercial()));
        imprimirDetalle.Click += (_, _) => GestionarDocumento(ventana, () =>
        {
            var detalle = Comercial();
            using var impresion = DocumentoFiscal.CrearImpresion($"Detalle de servicios · Pedido {pedido.Numero}",
                detalle.Paginas, detalle.VistaPrevia);
            using var selector = new PrintDialog { Document = impresion, UseEXDialog = true };
            if (selector.ShowDialog(ventana) == DialogResult.OK) impresion.Print();
        });
        guardarDetalle.Click += (_, _) => GestionarDocumento(ventana,
            () => GuardarPdf(ventana, $"Servicio-{pedido.Numero}", () => Comercial().Pdf()));
        enviarDetalle.Click += async (_, _) => await Enviar(ventana, pedido.Cliente.Correo, $"Servicio-{pedido.Numero}", () => Comercial().Pdf());
        AgregarFila(panel, Titulo("Detalle de servicios"));
        AgregarFila(panel, Etiqueta($"{pedido.Cliente.Nombre} · {Pesos(pedido.CalcularTotal())} · Documento comercial sin valor fiscal"));
        AgregarFila(panel, Fila(verDetalle, imprimirDetalle, guardarDetalle, enviarDetalle));

        var tipo = Lista();
        tipo.Width = 230;
        tipo.Items.AddRange(["E32 · Consumo", "E31 · Crédito fiscal"]);
        tipo.SelectedIndex = 0;
        var estado = Etiqueta("");
        var portal = Boton("Abrir Facturador DGII");
        var importar = Boton("Registrar XML y PDF emitidos");
        var guardarFiscal = Boton("Guardar PDF fiscal");
        var enviarFiscal = Boton("Enviar PDF fiscal");
        void Actualizar()
        {
            estado.Text = fiscal == null
                ? "Emite el comprobante en el sistema autorizado del negocio y registra sus archivos aquí."
                : $"Comprobante registrado · {fiscal.EncF}";
            importar.Enabled = tipo.Enabled = portal.Enabled = fiscal == null;
            guardarFiscal.Enabled = enviarFiscal.Enabled = fiscal != null;
        }

        portal.Click += (_, _) => GestionarDocumento(ventana, () =>
            Process.Start(new ProcessStartInfo("https://fg.dgii.gov.do/ecf/PortalFG/") { UseShellExecute = true }));
        importar.Click += (_, _) => GestionarDocumento(ventana, () =>
        {
            if (ImportarComprobante(ventana, pedido, tipo.SelectedIndex == 0 ? 32 : 31) is not { } recibido) return;
            fiscal = recibido;
            Actualizar();
        });
        byte[] PdfFiscal() => datos.ConsultarComprobante(sesion, pedido.Numero)?.Pdf ??
            throw new InvalidOperationException("Registra primero el comprobante emitido.");
        guardarFiscal.Click += (_, _) => GestionarDocumento(ventana, () => GuardarPdf(ventana, fiscal!.EncF, PdfFiscal));
        enviarFiscal.Click += async (_, _) => await Enviar(ventana, pedido.Cliente.Correo, fiscal!.EncF, PdfFiscal);
        AgregarFila(panel, Titulo("Comprobante fiscal electrónico"));
        AgregarFila(panel, estado);
        AgregarFila(panel, Fila(tipo, portal, importar));
        AgregarFila(panel, Fila(guardarFiscal, enviarFiscal));
        ventana.Controls.Add(panel);
        Actualizar();
        ventana.ShowDialog(this);
    });

    private ComprobanteRegistrado? ImportarComprobante(Form padre, Pedido pedido, int tipo)
    {
        var xml = new TextBox { Width = 310, ReadOnly = true };
        var pdf = new TextBox { Width = 310, ReadOnly = true };
        var comprador = new TextBox { Width = 155, MaxLength = 11 };
        var verificado = new CheckBox { AutoSize = true, Text = "Verifiqué la aceptación y que el PDF corresponde al XML" };
        var campos = new List<(string, Control)>
        {
            ("XML firmado", SelectorArchivo(xml, "XML (*.xml)|*.xml")),
            ("PDF oficial", SelectorArchivo(pdf, "Documento PDF (*.pdf)|*.pdf")),
            ("Validación", verificado)
        };
        if (tipo == 31) campos.Insert(0, ("RNC o cédula del comprador", comprador));
        ComprobanteRegistrado? resultado = null;
        using var ventana = new DialogoDatos($"Registrar E{tipo} · Pedido {pedido.Numero}", campos.ToArray(), "Registrar", () =>
            GestionarDocumento(padre, () =>
            {
                if (!verificado.Checked) throw new ArgumentException("Confirma que verificaste el comprobante en el sistema autorizado.");
                resultado = datos.RegistrarComprobante(sesion, pedido.Numero, tipo, comprador.Text.Trim(),
                    LeerArchivo(xml.Text, 1_000_000), LeerArchivo(pdf.Text, 8_000_000));
            }, propagar: true));
        return ventana.ShowDialog(padre) == DialogResult.OK ? resultado : null;
    }

    private static byte[] LeerArchivo(string ruta, int maximo)
    {
        if (string.IsNullOrEmpty(ruta)) throw new ArgumentException("Selecciona el XML y el PDF emitidos.");
        using var archivo = File.OpenRead(ruta);
        if (archivo.Length is <= 0 || archivo.Length > maximo) throw new ArgumentException("Uno de los archivos excede el tamaño permitido o está vacío.");
        var contenido = new byte[checked((int)archivo.Length)];
        archivo.ReadExactly(contenido);
        return contenido;
    }

    private static Control SelectorArchivo(TextBox ruta, string filtro)
    {
        var examinar = Boton("Examinar");
        examinar.Click += (_, _) =>
        {
            using var selector = new OpenFileDialog { Filter = filtro, CheckFileExists = true };
            if (selector.ShowDialog(examinar.FindForm()) == DialogResult.OK) ruta.Text = selector.FileName;
        };
        return Fila(ruta, examinar);
    }

    private async Task Enviar(Form padre, string destino, string nombre, Func<byte[]> obtenerPdf)
    {
        try { _ = CorreoSmtp.DireccionDestinatario(destino); }
        catch (ArgumentException ex)
        {
            MessageBox.Show(padre, ex.Message, "Correo", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (MessageBox.Show(padre, $"¿Enviar este PDF a {destino}?", "Confirmar envío", MessageBoxButtons.YesNo,
            MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        padre.Enabled = false;
        string? error = null;
        try
        {
            await Task.Run(() => new CorreoSmtp().Enviar(destino, "Lavandería · Documento de su pedido",
                "Adjuntamos el documento de su pedido.", $"{nombre}.pdf", obtenerPdf()));
        }
        catch (SmtpException ex) { error = CorreoSmtp.MensajeDeFallo(ex); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException
            or MySqlException or FormatException or IOException or PdfReaderException)
        {
            error = MensajeDocumento(ex);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Falló el envío del PDF: {0}", ex.GetType().Name);
            error = "No se pudo preparar o enviar el PDF. Puedes guardarlo e intentar el envío de nuevo.";
        }
        finally { if (!padre.IsDisposed) padre.Enabled = true; }
        if (!padre.IsDisposed)
            MessageBox.Show(padre, error ?? "El servidor de correo aceptó el envío.", "Correo", MessageBoxButtons.OK,
                error == null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }

    private static void GuardarPdf(Form padre, string nombre, Func<byte[]> obtenerPdf)
    {
        using var archivo = new SaveFileDialog { FileName = nombre + ".pdf", Filter = "Documento PDF (*.pdf)|*.pdf" };
        if (archivo.ShowDialog(padre) == DialogResult.OK) File.WriteAllBytes(archivo.FileName, obtenerPdf());
    }

    private static void VerDetalle(Form padre, DocumentoServicios documento)
    {
        using var ventana = new Form { Text = "Vista previa", StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(750, 690) };
        using var imagen = new PictureBox { Dock = DockStyle.Fill, BackColor = Color.Gainsboro, SizeMode = PictureBoxSizeMode.Zoom };
        var atras = Boton("Anterior");
        var siguiente = Boton("Siguiente");
        var posicion = Etiqueta("");
        int pagina = 0;
        void Mostrar()
        {
            var anterior = imagen.Image;
            imagen.Image = documento.VistaPrevia(pagina);
            anterior?.Dispose();
            posicion.Text = $"{pagina + 1} de {documento.Paginas}";
            atras.Enabled = pagina > 0;
            siguiente.Enabled = pagina + 1 < documento.Paginas;
        }
        atras.Click += (_, _) => { pagina--; Mostrar(); };
        siguiente.Click += (_, _) => { pagina++; Mostrar(); };
        var barra = Fila(atras, posicion, siguiente);
        barra.Dock = DockStyle.Top;
        ventana.Controls.Add(imagen);
        ventana.Controls.Add(barra);
        Mostrar();
        try { ventana.ShowDialog(padre); }
        finally { imagen.Image?.Dispose(); }
    }

    private static void GestionarDocumento(Form padre, Action trabajo, bool propagar = false)
    {
        try { trabajo(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException
            or XmlException or PdfReaderException or MySqlException or InvalidPrinterException or System.ComponentModel.Win32Exception)
        {
            if (propagar) throw new ArgumentException(MensajeDocumento(ex), ex);
            MostrarErrorDocumento(padre, ex);
        }
    }

    private static void MostrarErrorDocumento(Form padre, Exception ex) =>
        MessageBox.Show(padre, MensajeDocumento(ex), "Facturación", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static string MensajeDocumento(Exception ex) => ex switch
    {
        MySqlException => "No se pudo completar la operación en MySQL.",
        PdfReaderException => "El PDF seleccionado no se pudo leer.",
        XmlException => "No se pudo leer el XML del comprobante.",
        _ => ex.Message
    };
}
