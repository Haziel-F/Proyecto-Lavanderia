using Lavanderia.Dominio;
using Lavanderia.Infraestructura;
using System.Drawing.Drawing2D;

namespace Lavanderia.Presentacion;

internal static class Acceso
{
    public static Sesion? Entrar(BaseLavanderia datos)
    {
        using var ventana = CrearVentana(datos, out var sesion);
        return ventana.ShowDialog() == DialogResult.OK ? sesion() : null;
    }

    internal static Form CrearVentana(BaseLavanderia datos, out Func<Sesion?> leerSesion)
    {
        bool inicial = datos.RequiereAdministrador;
        var ventana = new Form
        {
            Text = "Lavandería · Acceso",
            StartPosition = FormStartPosition.CenterScreen,
            Font = new Font("Segoe UI", 11),
            AutoScaleMode = AutoScaleMode.Dpi,
            ClientSize = new Size(860, 510),
            MinimumSize = new Size(550, 490),
            MaximizeBox = false
        };
        var fondo = new FondoAcceso { Dock = DockStyle.Fill };
        var centro = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        centro.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        centro.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var tarjeta = new TableLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.None,
            Padding = new Padding(32, 24, 32, 25),
            BackColor = Color.FromArgb(18, 38, 77),
            ForeColor = Color.White
        };
        centro.Controls.Add(tarjeta, 0, 0);
        fondo.Controls.Add(centro);
        ventana.Controls.Add(fondo);

        var titulo = new Label
        {
            Text = inicial ? "Crear administrador" : "Iniciar sesión",
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 20),
            Margin = new Padding(0, 3, 0, 12)
        };
        tarjeta.Controls.Add(titulo, 0, tarjeta.RowCount++);
        var usuario = Campo("Usuario", 40, false);
        var clave = Campo("Contraseña", 256, true);
        TextBox? repetir = inicial ? Campo("Confirmar contraseña", 256, true) : null;
        var error = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(255, 197, 201),
            MaximumSize = new Size(290, 0),
            AccessibleRole = AccessibleRole.Alert
        };
        tarjeta.Controls.Add(error, 0, tarjeta.RowCount++);
        var entrar = new Button
        {
            Text = inicial ? "Crear cuenta" : "Entrar",
            Height = 41,
            Dock = DockStyle.Top,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(124, 188, 255),
            ForeColor = Color.FromArgb(14, 35, 64),
            Margin = new Padding(0, 9, 0, 0),
            Cursor = Cursors.Hand
        };
        entrar.FlatAppearance.BorderSize = 0;
        tarjeta.Controls.Add(entrar, 0, tarjeta.RowCount++);
        ventana.AcceptButton = entrar;
        ventana.Shown += (_, _) => usuario.Focus();
        Sesion? sesion = null;
        leerSesion = () => sesion;
        entrar.Click += (_, _) =>
        {
            try
            {
                if (inicial && clave.Text != repetir!.Text) throw new ArgumentException("Las contraseñas deben coincidir.");
                sesion = inicial ? datos.CrearAdministradorInicial(usuario.Text, clave.Text) :
                    datos.Autenticar(usuario.Text, clave.Text) ?? throw new ArgumentException("Usuario o contraseña incorrectos.");
                ventana.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                error.Text = ex.Message;
                if (!inicial) { clave.Clear(); clave.Focus(); }
            }
        };
        return ventana;

        TextBox Campo(string etiqueta, int maximo, bool secreto)
        {
            tarjeta.Controls.Add(new Label { Text = etiqueta, AutoSize = true, Margin = new Padding(0, 4, 0, 1) },
                0, tarjeta.RowCount++);
            var campo = new TextBox
            {
                Width = 290,
                MaxLength = maximo,
                UseSystemPasswordChar = secreto,
                AccessibleName = etiqueta,
                Margin = new Padding(0, 0, 0, 7)
            };
            tarjeta.Controls.Add(campo, 0, tarjeta.RowCount++);
            return campo;
        }
    }

    private sealed class FondoAcceso : Panel
    {
        public FondoAcceso()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (ClientSize.Width == 0 || ClientSize.Height == 0) return;
            using var gradiente = new LinearGradientBrush(ClientRectangle,
                Color.FromArgb(20, 33, 69), Color.FromArgb(15, 100, 138), 24);
            e.Graphics.FillRectangle(gradiente, ClientRectangle);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float ancho = ClientSize.Width, alto = ClientSize.Height;
            using var onda = new GraphicsPath();
            onda.AddBezier(0, alto * .78f, ancho * .25f, alto * .52f, ancho * .68f, alto * 1.12f, ancho, alto * .67f);
            onda.AddLine(ancho, alto, 0, alto);
            onda.CloseFigure();
            using var color = new SolidBrush(Color.FromArgb(95, 10, 31, 68));
            e.Graphics.FillPath(color, onda);
        }
    }
}
