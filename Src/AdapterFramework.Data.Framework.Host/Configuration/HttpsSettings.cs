namespace AdapterFramework.Data.Framework.Host.Configuration;

internal sealed class HttpsSettings
{
    public int Port { get; set; }

    public ServerCertificateSettings? ServerCertificate { get; set; }
}
