# Advanced security startup overrides

This document describes advanced `Host.exe` startup overrides for API request-origin protection and response security headers.

## Supported settings

| Application Setting | Feature | Host.exe Override | Default if not provided |
|---|---|---|---|
| `ApplicationSettings:Cors:AllowedOrigins` | Shared API protection | `--corsallowedorigins:<json>` | `[]`: no cross-origin browser access; native clients are not blocked merely for omitting `Origin`. |
| `ApplicationSettings:SecurityHeaders:ContentSecurityPolicy` | Shared API protection | `--securitycsp:<policy>` | `default-src 'none'; frame-ancestors 'none'` |
| `ApplicationSettings:RequestOriginValidation:AllowedHosts` | Shared API protection | `--apiallowedhosts:<json>` | Derived from binding mode (`BindAddress`) and approved machine names/addresses. |

## Override syntax

- `--corsallowedorigins` and `--apiallowedhosts` expect a JSON array string.
- `--securitycsp` expects a plain string policy value.

Examples:

```text
--corsallowedorigins:["https://ui.example.com","https://ops.example.com"]
--securitycsp:default-src 'none'; frame-ancestors 'none'
--apiallowedhosts:["localhost","127.0.0.1","adapter01.example.com"]
```

## Behavior notes

- Startup arguments override values in `appsettings.json`/`appsettings.<instance>.json`.
- Overrides are applied through in-memory configuration and remain active for the running process only (until the next restart).
- Invalid array payloads for `--corsallowedorigins` or `--apiallowedhosts` fail startup argument parsing.
- Allowlist entries are validated at startup and invalid entries fail host initialization with an explicit setting name and offending value.
