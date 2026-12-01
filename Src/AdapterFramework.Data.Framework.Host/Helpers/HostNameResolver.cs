using System;
using System.Net;
using System.Net.Sockets;

namespace AdapterFramework.Data.Framework.Host.Helpers;

public static class HostNameResolver
{
    public static HostNameSet Resolve()
    {
        string shortName = null;
        IPHostEntry ipHostEntry = null;

        try
        {
            shortName = Dns.GetHostName();
        }
        catch (SocketException e)
        {   
            throw new InvalidOperationException("Unable to resolve the local machine's host name.", e);
        }

        try
        {
            ipHostEntry = Dns.GetHostEntry(shortName);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("Unable to get the local machine's IPHostEntry.", e);
        }
        
        return new HostNameSet(shortName, ipHostEntry.HostName);    
    }
}
