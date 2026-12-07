namespace Lavanderia.Presentacion;

internal sealed class DialogoDatos : Form
{
    public DialogoDatos(string titulo, (string Etiqueta, Control Campo)[] campos, string aceptar, Action guardar)
    {
        Text = titulo;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = MinimizeBox = false;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AutoSize = true;
        Font = new Font("Segoe UI", 10);
        var panel = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(16), Dock = DockStyle.Fill };
        foreach (var (etiqueta, campo) in campos)
        {
            int fila = panel.RowCount++;
            panel.Controls.Add(new Label { Text = etiqueta, AutoSize = true, Anchor = AnchorStyles.Left }, 0, fila);
            panel.Controls.Add(campo, 1, fila);
        }
        var error = new Label { AutoSize = true, ForeColor = Color.Firebrick, MaximumSize = new Size(490, 0) };
        panel.Controls.Add(error, 0, panel.RowCount++);
        panel.SetColumnSpan(error, 2);
        var botones = new FlowLayoutPanel { AutoSize = true };
        var confirmar = new Button { Text = aceptar, AutoSize = true };
        var cancelar = new Button { Text = "Cancelar", DialogResult = DialogResult.Cancel, AutoSize = true };
        botones.Controls.AddRange([confirmar, cancelar]);
        panel.Controls.Add(botones, 1, panel.RowCount++);
        Controls.Add(panel);
        AcceptButton = confirmar;
        CancelButton = cancelar;
        confirmar.Click += (_, _) =>
        {
            try { guardar(); DialogResult = DialogResult.OK; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            { error.Text = ex.Message; }
        };
    }
}

