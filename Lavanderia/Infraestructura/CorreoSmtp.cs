using Lavanderia.Dominio;
using System.Net;
using System.Net.Mail;

namespace Lavanderia.Infraestructura;

internal sealed class CorreoSmtp : INotificador
{
    public bool Enviar(Aviso aviso)
    {
        if (!aviso.Vigente) return false;
        try
        {
            Enviar(aviso.Destino, $"Lavandería · {aviso.Motivo}", aviso.Mensaje);
            return true;
        }
        catch (Exception ex) when (ex is SmtpException or ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }

    public void Enviar(string destino, string asunto, string cuerpo, string? nombrePdf = null, byte[]? pdf = null)
    {
        var destinatario = DireccionDestinatario(destino);
        string? servidor = Leer("HOST"), origen = Leer("FROM");
        if (string.IsNullOrWhiteSpace(servidor) || string.IsNullOrWhiteSpace(origen))
            throw new InvalidOperationException("El correo del negocio todavía no está configurado.");
        if (!MailAddress.TryCreate(origen.Trim(), out var remitente))
            throw new InvalidOperationException("La dirección de envío configurada para el negocio no es válida.");
        var puerto = Leer("PORT") ?? "587";
        if (!int.TryParse(puerto, out int numero) || numero is < 1 or > 65535)
            throw new ArgumentException("El puerto SMTP no es válido.");
        var usuario = Leer("USER");
        var clave = Leer("PASSWORD");
        if (string.IsNullOrEmpty(usuario) != string.IsNullOrEmpty(clave))
            throw new InvalidOperationException("Revisa las credenciales SMTP del negocio.");
        using var cliente = new SmtpClient(servidor, numero)
        {
            EnableSsl = true,
            Timeout = 10000,
            UseDefaultCredentials = false,
            Credentials = string.IsNullOrEmpty(usuario) ? null : new NetworkCredential(usuario, clave)
        };
        using var mensaje = new MailMessage(remitente, destinatario)
        {
            Subject = asunto,
            Body = cuerpo
        };
        if (pdf != null) mensaje.Attachments.Add(new Attachment(new MemoryStream(pdf, false), nombrePdf!, "application/pdf"));
        cliente.Send(mensaje);
    }

    internal static MailAddress DireccionDestinatario(string destino)
    {
        destino = destino.Trim();
        if (!MailAddress.TryCreate(destino, out var direccion) || direccion.Address != destino)
            throw new ArgumentException("La dirección de correo del cliente no es válida. Corrígela en Editar cliente.");
        return direccion;
    }

    internal static string MensajeDeFallo(SmtpException error) => error switch
    {
        SmtpFailedRecipientException { StatusCode: SmtpStatusCode.MailboxUnavailable } rechazado
            when rechazado.Message.Contains("5.1.1", StringComparison.Ordinal) =>
            "El servidor no encontró la dirección de correo del cliente. Revísala en Editar cliente.",
        SmtpFailedRecipientException { StatusCode: SmtpStatusCode.MailboxUnavailable } =>
            "El servidor no encontró el buzón del cliente o no admite mensajes para esa dirección. Revísala en Editar cliente.",
        SmtpFailedRecipientException { StatusCode: SmtpStatusCode.MailboxNameNotAllowed or SmtpStatusCode.UserNotLocalTryAlternatePath } =>
            "El servidor rechazó la dirección de correo del cliente. Revísala en Editar cliente.",
        SmtpFailedRecipientException =>
            "El servidor no pudo entregar el PDF al destinatario. Revisa la dirección o inténtalo de nuevo más tarde.",
        _ => "El servidor de correo no confirmó el envío del PDF. Revisa la conexión y la configuración SMTP del negocio."
    };

    private static string? Leer(string nombre) => Environment.GetEnvironmentVariable($"LAVANDERIA_SMTP_{nombre}");
}
