using Lavanderia.Infraestructura;
using MySqlConnector;
using System.Security.Cryptography;

namespace Lavanderia.Presentacion;

internal static class ConfigurarMySql
{
    public static string? Mostrar()
    {
        using var ventana = new Form
        {
            Text = "Lavandería · Conectar MySQL",
            Font = new Font("Segoe UI", 10),
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximizeBox = false,
            MinimizeBox = false
        };
        var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(22) };
        var instrucciones = new Label
        {
            Text = "MySQL local · 127.0.0.1\nIntroduce las credenciales del servidor MySQL de este equipo.",
            AutoSize = true,
            Margin = new Padding(3, 3, 3, 12)
        };
        var preparar = new CheckBox { Text = "Preparar la base y crear una cuenta para la aplicación", AutoSize = true, Checked = true };
        var puerto = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 3306, Width = 95, AccessibleName = "Puerto MySQL" };
        var usuario = new TextBox { Text = "root", MaxLength = 32, Width = 340, AccessibleName = "Usuario MySQL" };
        var clave = new TextBox { UseSystemPasswordChar = true, MaxLength = 512, Width = 340, AccessibleName = "Contraseña MySQL" };
        var error = new Label { AutoSize = true, MaximumSize = new Size(410, 0), ForeColor = Color.Firebrick };
        var conectar = new Button { Text = "Conectar", AutoSize = true };
        var cancelar = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true };
        var acciones = new FlowLayoutPanel { AutoSize = true };
        acciones.Controls.AddRange([conectar, cancelar]);
        panel.Controls.AddRange([instrucciones, preparar, new Label { Text = "Puerto", AutoSize = true }, puerto,
            new Label { Text = "Usuario MySQL", AutoSize = true }, usuario,
            new Label { Text = "Contraseña MySQL", AutoSize = true }, clave, error, acciones]);
        ventana.Controls.Add(panel);
        ventana.AcceptButton = conectar;
        ventana.CancelButton = cancelar;
        ventana.Shown += (_, _) => clave.Focus();
        string? configuracion = null;
        conectar.Click += (_, _) =>
        {
            try
            {
                configuracion = ConexionMySqlLocal.Configurar((ushort)puerto.Value, usuario.Text, clave.Text, preparar.Checked);
                ventana.DialogResult = DialogResult.OK;
            }
            catch (Exception ex) when (ex is MySqlException or ArgumentException or IOException or UnauthorizedAccessException or CryptographicException)
            {
                error.Text = ex switch
                {
                    MySqlException { Number: 1045 } => "MySQL rechazó el usuario o la contraseña.",
                    MySqlException { Number: 1044 or 1142 or 1227 } => "La cuenta MySQL no tiene permisos para esta operación.",
                    MySqlException => "No se pudo conectar o preparar la base lavanderia. Revisa el puerto, TLS y el esquema.",
                    ArgumentException => ex.Message,
                    _ => "Windows no pudo guardar la conexión protegida para este usuario."
                };
                clave.Clear();
                clave.Focus();
            }
        };
        return ventana.ShowDialog() == DialogResult.OK ? configuracion : null;
    }
}
