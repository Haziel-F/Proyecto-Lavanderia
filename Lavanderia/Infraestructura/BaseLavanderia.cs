using Lavanderia.Dominio;
using MySqlConnector;
using System.Globalization;
using System.Security.Cryptography;

namespace Lavanderia.Infraestructura;

public sealed partial class BaseLavanderia : IRepositorioPedidos
{
    // Una huella borrada identifica una baja y conserva la identidad referenciada por la bitácora.
    private const string HuellaEliminada = "X'0000000000000000000000000000000000000000000000000000000000000000'";
    private readonly string cadena;
    private readonly Func<DateTimeOffset> reloj;

    public BaseLavanderia(string conexion, Func<DateTimeOffset>? reloj = null, bool inicializarEsquema = false)
    {
        var opciones = new MySqlConnectionStringBuilder(conexion);
        if (string.IsNullOrWhiteSpace(opciones.Database))
            throw new ArgumentException("La conexión MySQL debe indicar una base de datos.");
        bool local = opciones.Server is "localhost" or "127.0.0.1" or "::1";
        if (!local && opciones.SslMode != MySqlSslMode.VerifyFull)
            throw new ArgumentException("Para MySQL remoto configura SslMode=VerifyFull.");
        cadena = opciones.ConnectionString;
        this.reloj = reloj ?? (() => DateTimeOffset.Now);
        if (inicializarEsquema)
        {
            using var db = Abrir();
            using var comando = db.CreateCommand();
            using var esquema = typeof(BaseLavanderia).Assembly.GetManifestResourceStream("Lavanderia.EsquemaMySql.sql")!;
            using var lector = new StreamReader(esquema);
            comando.CommandText = lector.ReadToEnd();
            comando.ExecuteNonQuery();
        }
    }

    public bool RequiereAdministrador => Leer("SELECT COUNT(*) FROM Usuarios", r => r.GetInt32(0)).Single() == 0;

    public Sesion CrearAdministradorInicial(string nombre, string clave) => Escribir(tx =>
    {
        if (Convert.ToInt64(Escalar(tx, "SELECT COUNT(*) FROM Usuarios")) != 0)
            throw new InvalidOperationException("Ya existe una cuenta inicial.");
        return CrearCuenta(tx, null, nombre, clave, Rol.Administrador);
    });

    public Sesion? Autenticar(string nombre, string clave)
    {
        var credencial = Leer($"SELECT Id, Nombre, Rol, Sal, Hash FROM Usuarios WHERE Nombre = @nombre AND Hash <> {HuellaEliminada}",
            r => (Usuario: new Sesion(r.GetInt32(0), r.GetString(1), (Rol)r.GetInt32(2)), Sal: (byte[])r[3], Hash: (byte[])r[4]),
            ("@nombre", NormalizarUsuario(nombre))).SingleOrDefault();
        return credencial.Usuario != null && CryptographicOperations.FixedTimeEquals(
            Derivar(clave, credencial.Sal), credencial.Hash) ? credencial.Usuario : null;
    }

    public Sesion CrearEmpleado(Sesion actor, string nombre, string clave) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        return CrearCuenta(tx, actor, nombre, clave, Rol.Empleado);
    });

    public IReadOnlyList<CuentaOperativa> ConsultarEmpleados(Sesion actor) => Escribir<IReadOnlyList<CuentaOperativa>>(tx =>
    {
        ExigirAdministrador(tx, actor);
        return Leer(tx, $"SELECT Id, Nombre, Rol FROM Usuarios WHERE Rol IN (0,2) AND Hash <> {HuellaEliminada} ORDER BY Nombre", LeerCuentaOperativa);
    });

    public void ActualizarEmpleado(Sesion actor, CuentaOperativa cuenta, string? claveNueva) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        var anterior = Leer(tx, $"SELECT Id, Nombre, Rol FROM Usuarios WHERE Id=@id AND Rol IN (0,2) AND Hash <> {HuellaEliminada}",
            LeerCuentaOperativa, ("@id", cuenta.Id)).SingleOrDefault()
            ?? throw new ArgumentException("Selecciona una cuenta de empleado existente.");
        GuardarCambiosEmpleado(tx, actor, anterior, cuenta, claveNueva);
    });

    public void EliminarEmpleado(Sesion actor, int id) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        var cuenta = Leer(tx, $"SELECT Id, Nombre, Rol FROM Usuarios WHERE Id=@id AND Rol IN (0,2) AND Hash <> {HuellaEliminada}",
            LeerCuentaOperativa, ("@id", id)).SingleOrDefault();
        if (cuenta == null) return;
        Ejecutar(tx, $"UPDATE Usuarios SET Hash={HuellaEliminada} WHERE Id=@id", ("@id", id));
        Registrar(tx, actor, "Cuenta", $"Cuenta {id}", resultado: "Eliminada", antes: $"{cuenta.Usuario} · {cuenta.Rol}");
    });

    private static void ExigirCuentaActiva(MySqlTransaction tx, Sesion actor)
    {
        if (Escalar(tx, $"SELECT Id FROM Usuarios WHERE Id=@id AND Hash <> {HuellaEliminada}", ("@id", actor.Id)) == null)
            throw new CuentaInactivaException();
    }

    public void AsignarRegistro(Sesion actor, string nombre, bool habilitado) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        nombre = NormalizarUsuario(nombre);
        var anterior = Leer(tx, $"SELECT Id, Nombre, Rol FROM Usuarios WHERE Nombre=@nombre AND Rol IN (0,2) AND Hash <> {HuellaEliminada}",
            LeerCuentaOperativa, ("@nombre", nombre)).SingleOrDefault()
            ?? throw new ArgumentException("Indica una cuenta de empleado existente.");
        GuardarCambiosEmpleado(tx, actor, anterior, anterior with { Rol = habilitado ? Rol.Registro : Rol.Empleado }, null);
    });

    private static CuentaOperativa LeerCuentaOperativa(MySqlDataReader r) =>
        new(r.GetInt32(0), r.GetString(1), (Rol)r.GetInt32(2));

    private void GuardarCambiosEmpleado(MySqlTransaction tx, Sesion actor, CuentaOperativa anterior,
        CuentaOperativa cambio, string? claveNueva)
    {
        cambio = cambio with { Usuario = NormalizarUsuario(cambio.Usuario) };
        if (cambio.Rol is not (Rol.Empleado or Rol.Registro))
            throw new ArgumentException("Selecciona el rol Empleado o Registro.");
        ValidarCuenta(cambio.Usuario, claveNueva);
        if (cambio == anterior && claveNueva == null) return;
        if (Escalar(tx, "SELECT Id FROM Usuarios WHERE Nombre=@nombre AND Id<>@id",
            ("@nombre", cambio.Usuario), ("@id", cambio.Id)) != null)
            throw new ArgumentException("Ya existe una cuenta con ese usuario.");
        var sal = claveNueva == null ? null : RandomNumberGenerator.GetBytes(16);
        Ejecutar(tx, """
            UPDATE Usuarios SET Nombre=@nombre,Rol=@rol,Sal=COALESCE(@sal,Sal),Hash=COALESCE(@hash,Hash) WHERE Id=@id
            """, ("@nombre", cambio.Usuario), ("@rol", cambio.Rol), ("@sal", sal),
            ("@hash", claveNueva == null ? null : Derivar(claveNueva, sal!)), ("@id", cambio.Id));
        Registrar(tx, actor, "Cuenta", $"Cuenta {cambio.Id}", antes: $"{anterior.Usuario} · {anterior.Rol}",
            despues: $"{cambio.Usuario} · {cambio.Rol}" + (claveNueva == null ? "" : " · Contraseña restablecida"));
    }

    private static void ExigirRegistro(MySqlTransaction tx, Sesion usuario)
    {
        if (usuario.Rol != Rol.Registro ||
            Escalar(tx, $"SELECT Id FROM Usuarios WHERE Id=@id AND Rol=@rol AND Hash <> {HuellaEliminada}",
                ("@id", usuario.Id), ("@rol", Rol.Registro)) == null)
            throw new UnauthorizedAccessException("Solo el personal de Registro puede emitir o compartir documentos.");
    }

    private Sesion CrearCuenta(MySqlTransaction tx, Sesion? actor, string nombre, string clave, Rol rol)
    {
        nombre = NormalizarUsuario(nombre);
        ValidarCuenta(nombre, clave);
        if (Escalar(tx, "SELECT Id FROM Usuarios WHERE Nombre = @nombre", ("@nombre", nombre)) != null)
            throw new ArgumentException("Ya existe una cuenta con ese usuario.");
        var sal = RandomNumberGenerator.GetBytes(16);
        int id = Insertar(tx, "INSERT INTO Usuarios(Nombre,Rol,Sal,Hash) VALUES(@nombre,@rol,@sal,@hash)",
            ("@nombre", nombre), ("@rol", rol), ("@sal", sal), ("@hash", Derivar(clave, sal)));
        var cuenta = new Sesion(id, nombre, rol);
        Registrar(tx, actor ?? cuenta, "Cuenta", nombre, despues: rol.ToString());
        return cuenta;
    }

    private static string NormalizarUsuario(string nombre) => nombre.Trim().ToLowerInvariant();
    private static void ValidarCuenta(string nombre, string? clave)
    {
        if (nombre.Length is < 3 or > 40) throw new ArgumentException("Usa un nombre de usuario de 3 a 40 caracteres.");
        if (clave?.Length is < 8 or > 256) throw new ArgumentException("Usa una contraseña de 8 a 256 caracteres.");
    }
    private static byte[] Derivar(string clave, byte[] sal) =>
        Rfc2898DeriveBytes.Pbkdf2(clave, sal, 600_000, HashAlgorithmName.SHA256, 32);

    private static void ExigirAdministrador(MySqlTransaction tx, Sesion usuario)
    {
        if (usuario.Rol != Rol.Administrador ||
            Escalar(tx, "SELECT Id FROM Usuarios WHERE Id=@id AND Nombre=@nombre AND Rol=@rol",
                ("@id", usuario.Id), ("@nombre", usuario.Usuario), ("@rol", Rol.Administrador)) == null)
            throw new UnauthorizedAccessException("Solo un administrador puede realizar esta operación.");
    }

    public IReadOnlyList<Cliente> Clientes() => Leer(
        "SELECT Id, Nombre, Telefono, Correo FROM Clientes ORDER BY Nombre, Id", LeerCliente);

    public void ActualizarCliente(Sesion actor, Cliente cliente) => Escribir(tx =>
    {
        ExigirCuentaActiva(tx, actor);
        var anterior = Leer(tx, "SELECT Id, Nombre, Telefono, Correo FROM Clientes WHERE Id=@id", LeerCliente,
            ("@id", cliente.Id)).Single();
        if (anterior == cliente) return;
        Ejecutar(tx, "UPDATE Clientes SET Nombre=@nombre, Telefono=@telefono, Correo=@correo WHERE Id=@id",
            ("@nombre", cliente.Nombre), ("@telefono", cliente.Telefono), ("@correo", cliente.Correo), ("@id", cliente.Id));
        var cambios = new[] { anterior.Nombre != cliente.Nombre ? "Nombre" : null,
            anterior.Telefono != cliente.Telefono ? "Teléfono" : null, anterior.Correo != cliente.Correo ? "Correo" : null };
        Registrar(tx, actor, "Cliente", $"Cliente {cliente.Id}", despues: string.Join(", ", cambios.Where(c => c != null)));
    });

    private static Cliente LeerCliente(MySqlDataReader r) => new(r.GetString(1), r.GetString(2), r.GetString(3))
    { Id = r.GetInt32(0) };

    public IReadOnlyList<EntradaCatalogo> Catalogo() => Leer(
        "SELECT Id, Nombre, Tipo, Tarifa, Activo FROM Servicios ORDER BY Id", LeerServicio);

    private static EntradaCatalogo LeerServicio(MySqlDataReader r) => new(r.GetInt32(0), r.GetString(1),
        (TipoServicio)r.GetInt32(2), Decimal(r, 3), r.GetBoolean(4));

    public int GuardarServicio(Sesion actor, EntradaCatalogo servicio) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        var nombre = servicio.Nombre.Trim();
        if (nombre.Length is < 1 or > 80 || servicio.Tarifa <= 0 || servicio.Tarifa > 999999m ||
            decimal.Round(servicio.Tarifa, 2) != servicio.Tarifa || !Enum.IsDefined(servicio.Tipo))
            throw new ArgumentException("Indica nombre, tipo y una tarifa positiva con hasta dos decimales.");
        var anterior = Leer(tx, "SELECT Id, Nombre, Tipo, Tarifa, Activo FROM Servicios WHERE Id=@id",
            LeerServicio, ("@id", servicio.Id)).SingleOrDefault();
        if (servicio.Id != 0 && anterior == null) throw new ArgumentException("Servicio no encontrado.");
        if (Escalar(tx, "SELECT Id FROM Servicios WHERE Nombre=@nombre AND Id<>@id",
            ("@nombre", nombre), ("@id", servicio.Id)) != null) throw new ArgumentException("Ese nombre ya existe.");
        if (anterior != null && servicio.Tipo != anterior.Tipo)
            throw new ArgumentException("Crea otro servicio para ofrecer un tipo de trabajo distinto.");
        (string, object?)[] valores = [("@nombre", nombre), ("@tipo", servicio.Tipo), ("@tarifa", servicio.Tarifa),
            ("@activo", servicio.Activo), ("@id", servicio.Id)];
        int id = servicio.Id;
        if (anterior == null)
            id = Insertar(tx, "INSERT INTO Servicios(Nombre,Tipo,Tarifa,Activo) VALUES(@nombre,@tipo,@tarifa,@activo)", valores);
        else
            Ejecutar(tx, "UPDATE Servicios SET Nombre=@nombre,Tarifa=@tarifa,Activo=@activo WHERE Id=@id", valores);
        string Describir(EntradaCatalogo s) => $"{s.Nombre} · {s.Tipo} · RD$ {s.Tarifa.ToString("0.00", CultureInfo.InvariantCulture)} · {(s.Activo ? "Activo" : "Inactivo")}";
        Registrar(tx, actor, "Catálogo", $"Servicio {id}", antes: anterior == null ? null : Describir(anterior),
            despues: Describir(servicio with { Nombre = nombre }));
        return id;
    });

    // Disponible es TINYINT en las instalaciones existentes. El valor 2 conserva una baja sin conceder DELETE.
    private const int EquipoEliminado = 2;

    public IReadOnlyList<Equipo> Equipos() => Leer("""
        SELECT Id, Nombre, Tipo, Disponible FROM Equipos WHERE Disponible<>@eliminado ORDER BY Id
        """, LeerEquipo, ("@eliminado", EquipoEliminado));

    public void CrearEquipo(Sesion actor, string nombre, TipoEquipo tipo, bool disponible = true) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        nombre = nombre.Trim();
        if (nombre.Length is < 1 or > 80 || !Enum.IsDefined(tipo))
            throw new ArgumentException("Indica el nombre y el tipo de equipo.");
        int id = Insertar(tx, "INSERT INTO Equipos(Nombre,Tipo,Disponible) VALUES(@nombre,@tipo,@disponible)",
            ("@nombre", nombre), ("@tipo", tipo), ("@disponible", disponible));
        Registrar(tx, actor, "Equipo", $"Equipo {id}", despues: DescribirEquipo(new(id, nombre, tipo, disponible)));
    });

    public void EliminarEquipo(Sesion actor, int id) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        var equipo = BuscarEquipo(tx, id);
        if (equipo == null) return;
        Ejecutar(tx, "UPDATE Equipos SET Disponible=@eliminado WHERE Id=@id",
            ("@eliminado", EquipoEliminado), ("@id", id));
        Registrar(tx, actor, "Equipo", $"Equipo {id}", resultado: "Eliminado", antes: DescribirEquipo(equipo));
    });

    public void CambiarEquipo(Sesion actor, int id, bool disponible) => Escribir(tx =>
    {
        ExigirAdministrador(tx, actor);
        var anterior = BuscarEquipo(tx, id) ?? throw new ArgumentException("Equipo no encontrado.");
        if (anterior.Disponible == disponible) return;
        Ejecutar(tx, "UPDATE Equipos SET Disponible=@disponible WHERE Id=@id", ("@disponible", disponible), ("@id", id));
        Registrar(tx, actor, "Equipo", $"Equipo {id}", antes: DescribirEquipo(anterior),
            despues: DescribirEquipo(anterior with { Disponible = disponible }));
    });

    private static Equipo LeerEquipo(MySqlDataReader r) =>
        new(r.GetInt32(0), r.GetString(1), (TipoEquipo)r.GetInt32(2), r.GetBoolean(3));

    private static Equipo? BuscarEquipo(MySqlTransaction tx, int id) =>
        Leer(tx, "SELECT Id, Nombre, Tipo, Disponible FROM Equipos WHERE Id=@id AND Disponible<>@eliminado",
            LeerEquipo, ("@id", id), ("@eliminado", EquipoEliminado)).SingleOrDefault();

    private static string DescribirEquipo(Equipo equipo) =>
        $"{equipo.Nombre} · {equipo.Tipo} · {(equipo.Disponible ? "Disponible" : "Fuera de servicio")}";

    public IReadOnlyList<Actividad> ConsultarActividad(Sesion actor, DateTime? fecha, string usuario, string tipo) =>
        Escribir<IReadOnlyList<Actividad>>(tx =>
        {
            ExigirAdministrador(tx, actor);
            return Leer(tx, """
                SELECT b.Fecha,u.Nombre,b.Tipo,b.Registro,b.Resultado,b.Antes,b.Despues
                FROM Bitacora b JOIN Usuarios u ON u.Id=b.UsuarioId
                WHERE (@fecha IS NULL OR substr(b.Fecha,1,10)=@fecha)
                AND (@usuario='' OR instr(u.Nombre,@usuario)>0) AND (@tipo='' OR b.Tipo=@tipo)
                ORDER BY b.Id DESC
                """, r => new Actividad(DateTimeOffset.Parse(r.GetString(0), CultureInfo.InvariantCulture),
                    r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Opcional(r, 5), Opcional(r, 6)),
                ("@fecha", fecha?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("@usuario", NormalizarUsuario(usuario)), ("@tipo", tipo));
        });

    private void Registrar(MySqlTransaction tx, Sesion actor, string tipo, string registro,
        string resultado = "Guardado", string? antes = null, string? despues = null) =>
        Ejecutar(tx, """
            INSERT INTO Bitacora(Fecha,UsuarioId,Tipo,Registro,Resultado,Antes,Despues)
            VALUES(@fecha,@actor,@tipo,@registro,@resultado,@antes,@despues)
            """, ("@fecha", reloj().ToString("O", CultureInfo.InvariantCulture)), ("@actor", actor.Id),
            ("@tipo", tipo), ("@registro", registro), ("@resultado", resultado), ("@antes", antes), ("@despues", despues));

    private MySqlConnection Abrir()
    {
        var db = new MySqlConnection(cadena);
        db.Open();
        return db;
    }

    private T Escribir<T>(Func<MySqlTransaction, T> trabajo)
    {
        using var db = Abrir();
        using var tx = db.BeginTransaction();
        // Serializa las escrituras de mostradores distintos, incluida la reserva de secuencias.
        Escalar(tx, "SELECT Id FROM ControlEscritura WHERE Id=1 FOR UPDATE");
        var resultado = trabajo(tx);
        tx.Commit();
        return resultado;
    }

    private void Escribir(Action<MySqlTransaction> trabajo) =>
        Escribir(tx => { trabajo(tx); return true; });

    private List<T> Leer<T>(string sql, Func<MySqlDataReader, T> mapear, params (string, object?)[] valores)
    {
        using var db = Abrir();
        using var tx = db.BeginTransaction();
        return Leer(tx, sql, mapear, valores);
    }

    private static List<T> Leer<T>(MySqlTransaction tx, string sql, Func<MySqlDataReader, T> mapear,
        params (string, object?)[] valores)
    {
        using var cmd = Comando(tx, sql, valores);
        using var r = cmd.ExecuteReader();
        List<T> datos = [];
        while (r.Read()) datos.Add(mapear(r));
        return datos;
    }

    private static int Ejecutar(MySqlTransaction tx, string sql, params (string, object?)[] valores)
    {
        using var cmd = Comando(tx, sql, valores);
        return cmd.ExecuteNonQuery();
    }

    private static object? Escalar(MySqlTransaction tx, string sql, params (string, object?)[] valores)
    {
        using var cmd = Comando(tx, sql, valores);
        return cmd.ExecuteScalar();
    }

    private static int Insertar(MySqlTransaction tx, string sql, params (string, object?)[] valores)
    {
        using var cmd = Comando(tx, sql, valores);
        cmd.ExecuteNonQuery();
        return checked((int)cmd.LastInsertedId);
    }

    private static MySqlCommand Comando(MySqlTransaction tx, string sql, (string, object?)[] valores)
    {
        var cmd = tx.Connection!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (nombre, dato) in valores)
            cmd.Parameters.AddWithValue(nombre, dato switch
            {
                null => DBNull.Value,
                DateTime fecha => fecha.ToString("O", CultureInfo.InvariantCulture),
                Enum enumeracion => Convert.ToInt32(enumeracion),
                _ => dato
            });
        return cmd;
    }

    private static decimal Decimal(MySqlDataReader r, int i) =>
        r.GetDecimal(i);
    private static DateTime Fecha(MySqlDataReader r, int i) =>
        DateTime.Parse(r.GetString(i), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    private static string? Opcional(MySqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}


internal sealed class CuentaInactivaException()
    : InvalidOperationException("Esta cuenta fue eliminada. Cierra la sesión e inicia con una cuenta activa.");