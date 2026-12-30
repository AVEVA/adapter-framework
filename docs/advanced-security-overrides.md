# Advanced security startup overrides

This document describes `Host.exe` startup overrides for Windows authentication and API request protection.

## Supported settings

| Application Setting | Feature | Host.exe Override | Default if not provided |
|---|---|---|---|
| `ApplicationSettings:Authentication:Mode` | Windows beta authentication | `--authmode:Kerberos` or `--authmode:None` | The configured mode, or `None` on a loopback-only bind. Bearer is not supported in this beta. |
| `ApplicationSettings:Authorization:AccessAdapter:Kerberos:LocalGroup:Name` and `Sid` | Windows group authorization | `--kerberoslocalgroup:<name>` and `--kerberoslocalgroupsid:<sid>` | Both values must be available in the effective configuration when Kerberos is selected. |
| `ApplicationSettings:BindAddress` | Listener address | `--bindaddress:<address>` | The configured address, or loopback if not configured. `None` requires loopback. |
| `ApplicationSettings:Cors:AllowedOrigins` | Shared API protection | `--corsallowedorigins:<json>` | `[]`: no cross-origin browser access; native clients are not blocked merely for omitting `Origin`. |
| `ApplicationSettings:SecurityHeaders:ContentSecurityPolicy` | Shared API protection | `--securitycsp:<policy>` | `default-src 'none'; frame-ancestors 'none'` |
| `ApplicationSettings:RequestOriginValidation:AllowedHosts` | Shared API protection | `--apiallowedhosts:<json>` | Derived from binding mode (`BindAddress`) and approved machine names/addresses. |

## Override syntax

- `--corsallowedorigins` and `--apiallowedhosts` expect a JSON array string.
- `--securitycsp` expects a plain string policy value.
- For HTTPS, pass `--httpscertthumbprint:<thumbprint>` for a pre-provisioned Windows store certificate, or pass both `--httpscertpath:<file>` and `--httpscertkeypath:<file>` for a PEM pair. These selectors also work with a pre-provisioned self-signed certificate. The host does not generate certificates.

Examples:

```text
--corsallowedorigins:["https://ui.example.com","https://ops.example.com"]
--securitycsp:default-src 'none'; frame-ancestors 'none'
--apiallowedhosts:["localhost","127.0.0.1","adapter01.example.com"]
```

## Behavior notes

- Startup arguments override values in `appsettings.json`/`appsettings.<instance>.json`.
- Overrides are applied through in-memory configuration and remain active for the running process only (until the next restart).
- `--kerberoslocalgroup` and `--kerberoslocalgroupsid` require the effective authentication mode to be `Kerberos`, whether set in the file or by `--authmode`.
- Invalid array payloads for `--corsallowedorigins` or `--apiallowedhosts` fail startup argument parsing.
- Allowlist entries are validated at startup and invalid entries fail host initialization with an explicit setting name and offending value.
