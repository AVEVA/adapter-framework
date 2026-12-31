# Adapter Host startup arguments for Windows

This guide describes the Windows beta for host products such as Historian and MES Agent. The arguments go to the adapter executable, not to `msiexec`. The beta supports `Kerberos` and loopback-only `None`; it does not support OIDC (`Bearer`).

## Startup compatibility

- Rebuild and package the product host against the beta Adapter Framework. Passing the new arguments to a host built against an older Framework does not add support. Keep the product's own executable and startup logic; both Historian and MES already forward `args` to `SystemHost.RunAsync`.
- Keep a readable settings file beside the executable, even when passing overrides. The host reads `appsettings.json` by default. `--instance:2` selects `appsettings.2.json` instead; it does not merge the two files.
- Pass each `--name:value` as **one argument**, even when the value contains spaces or embedded quotes. Names are case-insensitive; keep the colon and pass each option once. Use an argument array in PowerShell 7, or add each value separately to `ProcessStartInfo.ArgumentList` in a .NET launcher.
- Overrides apply to that process only and are not written back. Pass them again on restart. Concurrent instances on the same host should use different ports and writable data directories. The beta reads `ApplicationSettings:Https:Port`, not the legacy `ApplicationSettings:Port`; `--port` overrides the new setting.

| Startup argument | Behavior |
|---|---|
| `--port:<port>` | Overrides `ApplicationSettings:Https:Port`. Accepted range: `1024` to `49151`. |
| `--applicationdatadirectory:<directory>` | Overrides `ApplicationSettings:ApplicationDataDirectory`. Use a directory writable by the adapter's run identity. |
| `--instance:<id>` | Selects the settings file. Omit it or pass `1` for `appsettings.json`. |
| `--devicename:<name>` | Overrides `ApplicationSettings:DeviceName`. |
| `--bindaddress:<address>` | Overrides `ApplicationSettings:BindAddress`. If unset, the host binds to loopback. `None` requires a loopback bind. |

## Authentication and request protection

| Startup argument | Behavior |
|---|---|
| `--authmode:Kerberos` or `--authmode:None` | Overrides `ApplicationSettings:Authentication:Mode`. If no mode is configured, the host uses `None`. |
| `--kerberoslocalgroup:<name>` and `--kerberoslocalgroupsid:<sid>` | Set the Windows authorization group's name and security identifier (SID) under `ApplicationSettings:Authorization:AccessAdapter:Kerberos:LocalGroup`. The effective name and SID must identify the same local group. Supply these arguments only when the effective mode is `Kerberos`. |
| `--apiallowedhosts:<json>` | Overrides `ApplicationSettings:RequestOriginValidation:AllowedHosts`. Supply a JSON array of hostnames or IPv4 addresses without schemes or ports. If empty or unset, the host derives the allowed hosts from the bind address and machine names. |
| `--corsallowedorigins:<json>` | Overrides `ApplicationSettings:Cors:AllowedOrigins`. Supply a JSON array of browser origins, including scheme and any non-default port. An empty list does not allow cross-origin browser access; native clients do not need an `Origin` header. |
| `--securitycsp:<policy>` | Overrides `ApplicationSettings:SecurityHeaders:ContentSecurityPolicy`. Default: `default-src 'none'; frame-ancestors 'none'`. Pass the policy as one string. |

Invalid JSON arrays or allowlist entries cause startup to fail. Configuration API requests need `X-Requested-With: XMLHttpRequest` (except browser preflight requests). Use a hostname that is on the allowed-host list and matches the certificate. For Kerberos, use a domain-joined host, register the `HTTP/<hostname>` service principal name for the adapter's run identity, and use Windows credentials authorized by the configured group.

## Server certificate and HSTS

Select **either** a Windows certificate-store entry or a PEM certificate and private-key file pair. Use a certificate that the caller trusts and that covers the name or address it connects to. The adapter process must be able to read its private key. These selectors work with pre-provisioned self-signed and CA-issued certificates; the host does not generate a certificate or substitute one when selection fails.

| Startup argument | Behavior |
|---|---|
| `--httpscertthumbprint:<thumbprint>` | Selects a Windows store certificate by its 40-digit hexadecimal thumbprint, not by subject or friendly name. |
| `--httpscertstorelocation:<location>` and `--httpscertstorename:<name>` | Optional with a startup thumbprint. Default to `LocalMachine` and `My` (Personal), even if the settings file specifies a different store. `CurrentUser` refers to the adapter's run identity. |
| `--httpscertpath:<file>` and `--httpscertkeypath:<file>` | Together select file mode. Use absolute paths to the PEM certificate and private key. Pass the key path, not its contents. |
| `--httpscertvalidationmode:<mode>` | Optional with either selector: `Strict` or `AllowExpiredAndRevoked`. If omitted, the file's value applies; if neither sets it, the default is `AllowExpiredAndRevoked`. |

HTTP Strict Transport Security (HSTS) tells supporting clients to use HTTPS for future requests. On this beta, these switches override `ApplicationSettings:Https:Hsts`, independently of certificate selection:

| Startup argument | Default if unset in both arguments and settings |
|---|---|
| `--httpshstsenabled:<true\|false>` | `true` |
| `--httpshstsmaxagedays:<days>` | `1`; valid range `0` to `36500` |
| `--httpshstsincludesubdomains:<true\|false>` | `false` |
| `--httpshstspreload:<true\|false>` | `false` |

## Example: Historian Agent with Kerberos and a Windows store certificate

Historian's development launch profile already passes `--port:32560` and `--ApplicationDataDirectory:E:\Adapter`. Extend the arguments supplied by the production launcher in the same way. The example uses a placeholder DNS name, group SID, and thumbprint; replace them with values for the deployment.

```powershell
$launchArgs = @(
    '--port:32560'
    '--ApplicationDataDirectory:E:\Adapter'
    '--authmode:Kerberos'
    '--kerberoslocalgroup:Adapter Administrators'
    '--kerberoslocalgroupsid:<group SID>'
    '--bindaddress:adapter01.example.com'
    '--httpscertthumbprint:<certificate thumbprint>'
    '--httpscertstorelocation:LocalMachine'
    '--httpscertstorename:My'
    '--httpscertvalidationmode:Strict'
    '--apiallowedhosts:["adapter01.example.com"]'
)
& .\AVEVA.Data.System.Host.exe @launchArgs
$adapterExitCode = $LASTEXITCODE
```

## Example: MES Agent with a self-signed PEM certificate

The MES Windows setup registers the host with `--service`; the existing port and data directory are set in `appsettings.json`. This example is a **manual foreground** test after rebuilding, not a service registration command. Stop the installed instance first or choose a different port and data directory so the two instances do not collide. Use a pre-provisioned certificate that covers `127.0.0.1` when connecting by IP.

```powershell
$launchArgs = @(
    '--port:5590'
    '--applicationdatadirectory:Adapters/MESEventsTOCONNECT'
    '--authmode:None'
    '--bindaddress:127.0.0.1'
    '--httpscertpath:C:\Adapter Certificates\adapter.pem'
    '--httpscertkeypath:C:\Adapter Certificates\adapter.key'
    '--apiallowedhosts:["localhost","127.0.0.1"]'
)
& .\OSIsoft.Data.System.Host.exe @launchArgs
$adapterExitCode = $LASTEXITCODE
```

For the installed MES service, provision the equivalent settings through setup or its service launcher. If the port is overridden at launch, any client that reads the port from a file must be configured to use the same effective port.

## Check startup and renew the certificate

1. **Check readiness separately from process launch.** Use a bounded request to the configuration API at the intended name and port, with normal certificate validation and the configured authentication. A process ID alone does not show that the listener is ready.
2. **Capture the failure reason.** Keep console output and check `Logs\System-<yyyyMMdd>.txt` under the instance's effective data directory. For certificate errors, look for `HttpsCertificateUnavailable`, which identifies the selector and failing check. The stock host returns exit code `1` for a `HostInitializationException`; check the exit code after the child exits. A product wrapper that calls `SystemHost.RunAsync` directly should handle startup exceptions and decide what to report or return; the stock executable's exit handling is not inherited.
3. **Restart to change a startup argument.** For a new thumbprint, stop the old process and wait for it to exit, then relaunch with the new thumbprint and verify the certificate presented. File-mode renewal can reload replacement certificate and key material at the same paths; changing the paths passed at startup requires a restart.

This beta guide complements the versioned settings and argument reference tracked in [ADO 5310623](https://dev.azure.com/AVEVA-VSTS/Research%20and%20Development/_workitems/edit/5310623).
