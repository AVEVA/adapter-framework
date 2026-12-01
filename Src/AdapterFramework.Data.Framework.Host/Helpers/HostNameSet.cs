using System;

namespace AdapterFramework.Data.Framework.Host.Helpers;

public class HostNameSet
{
    public string ShortName { get; }

    public string FQDN { get; }

    public HostNameSet(string shortName, string fQDN)
    {
        if (shortName is null && fQDN is null)
        {
            throw new ArgumentException("Either a short name or a FQDN must be provided.");
        }

        ShortName = shortName;
        FQDN = fQDN;
    }
}
