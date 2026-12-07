using Lavanderia.Infraestructura;
using Lavanderia.Presentacion;
using MySqlConnector;

namespace Lavanderia;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var instancia = new Mutex(true, @"Local\Lavanderia.Mostrador", out var primeraInstancia);
        if (!primeraInstancia)
        {
            MessageBox.Show("La lavandería ya está abierta en esta sesión de Windows.", "Lavandería");
            return;
        }
        try
        {
            bool instalar = args.Contains("--inicializar-mysql");
            bool configurar = args.Contains("--configurar-mysql");
            var conexion = configurar ? null : ConexionMySqlLocal.Leer();
            if (instalar && conexion == null)
                throw new ArgumentException("Configura LAVANDERIA_MYSQL con una cuenta de instalación del esquema.");
            conexion ??= ConfigurarMySql.Mostrar();
            if (conexion == null) return;
            var datos = new BaseLavanderia(conexion, FormularioPrincipal.HoraDominicana, instalar);
            if (instalar) return;
            while (Acceso.Entrar(datos) is { } sesion)
            {
                using var formulario = new FormularioPrincipal(datos, sesion);
                Application.Run(formulario);
                if (!formulario.SesionCerrada) break;
            }
        }
        catch (MySqlException)
        {
            MessageBox.Show("No se pudo acceder a MySQL. Revisa el servidor, las credenciales y la instalación del esquema.",
                "Lavandería", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message, "Configuración de Lavandería", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Environment.ExitCode = 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            MessageBox.Show("La conexión protegida no se pudo leer. Abre la aplicación con --configurar-mysql para volver a configurarla.",
                "Conexión MySQL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Environment.ExitCode = 1;
        }
    }
}
