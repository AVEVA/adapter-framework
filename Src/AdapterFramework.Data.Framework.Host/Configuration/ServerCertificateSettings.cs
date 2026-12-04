using System.Security.Cryptography.X509Certificates;

namespace AdapterFramework.Data.Framework.Host.Configuration;

public sealed class ServerCertificateSettings
{
    public CertificateSelectionMode SelectionMode { get; set; }

    public string Thumbprint { get; set; }

    public StoreName StoreName { get; set; } = StoreName.My;

    public StoreLocation StoreLocation { get; set; } = StoreLocation.LocalMachine;

    public string Path { get; set; }

    public string KeyPath { get; set; }

    public CertificateValidationMode ValidationMode { get; set; } = CertificateValidationMode.AllowExpiredAndRevoked;
}
