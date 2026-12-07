using MySqlConnector;
using System.Security.Cryptography;
using System.Text;

namespace Lavanderia.Infraestructura;

internal static class ConexionMySqlLocal
{
    private static readonly string Archivo = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lavanderia", "mysql.dpapi");

    public static string? Leer()
    {
        var entorno = Environment.GetEnvironmentVariable("LAVANDERIA_MYSQL");
        if (!string.IsNullOrWhiteSpace(entorno)) return entorno;
        if (!File.Exists(Archivo)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(Archivo), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static string Configurar(ushort puerto, string usuario, string clave, bool preparar)
    {
        var opciones = new MySqlConnectionStringBuilder
        {
            Server = "127.0.0.1",
            Port = puerto,
            UserID = usuario.Trim(),
            Password = clave,
            SslMode = MySqlSslMode.Required,
            ConnectionTimeout = 5,
            Database = preparar ? "" : "lavanderia"
        };
        if (string.IsNullOrWhiteSpace(opciones.UserID)) throw new ArgumentException("Escribe el usuario de MySQL.");

        if (!preparar)
        {
            VerificarYGuardar(opciones.ConnectionString);
            return opciones.ConnectionString;
        }

        using var instalacion = new MySqlConnection(opciones.ConnectionString);
        instalacion.Open();
        using var sql = instalacion.CreateCommand();
        sql.CommandText = "CREATE DATABASE IF NOT EXISTS `lavanderia` CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci";
        sql.ExecuteNonQuery();
        opciones.Database = "lavanderia";
        _ = new BaseLavanderia(opciones.ConnectionString, inicializarEsquema: true);

        // Tanto el nombre de la cuenta como el secreto se generan con caracteres hexadecimales.
        var cuenta = "lav_app_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var secreto = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var identidad = $"'{cuenta}'@'127.0.0.1'";
        sql.CommandText = $"CREATE USER {identidad} IDENTIFIED BY '{secreto}' REQUIRE SSL";
        sql.ExecuteNonQuery();
        try
        {
            sql.CommandText = $"GRANT SELECT, INSERT, UPDATE ON `lavanderia`.* TO {identidad}";
            sql.ExecuteNonQuery();
            opciones.UserID = cuenta;
            opciones.Password = secreto;
            VerificarYGuardar(opciones.ConnectionString);
            return opciones.ConnectionString;
        }
        catch
        {
            try
            {
                sql.CommandText = $"DROP USER {identidad}";
                sql.ExecuteNonQuery();
            }
            catch (MySqlException) { }
            throw;
        }
    }

    private static void VerificarYGuardar(string conexion)
    {
        _ = new BaseLavanderia(conexion).RequiereAdministrador;
        Directory.CreateDirectory(Path.GetDirectoryName(Archivo)!);
        var bytes = Encoding.UTF8.GetBytes(conexion);
        try
        {
            var cifrado = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            var temporal = Archivo + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporal, cifrado);
                File.Move(temporal, Archivo, true);
            }
            finally { if (File.Exists(temporal)) File.Delete(temporal); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
