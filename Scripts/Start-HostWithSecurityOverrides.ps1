param(
	[string]$Instance = "1",
	[string]$ApplicationDataDirectory = "Adapters/Platform",
	[int]$HttpsPort = 5590,
	[string]$BindAddress = "0.0.0.0",
	[string]$CorsAllowedOriginsJson = '["https://ui.example.com","https://ops.example.com"]',
	[string]$ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'",
	[string]$ApiAllowedHostsJson = '["localhost","127.0.0.1"]',
	[string]$HostExePath = ".\\AdapterFramework.Data.System.Host.exe"
)

$arguments = @(
	"--instance:$Instance",
	"--applicationdatadirectory:$ApplicationDataDirectory",
	"--port:$HttpsPort",
	"--bindaddress:$BindAddress",
	"--corsallowedorigins:$CorsAllowedOriginsJson",
	"--securitycsp:$ContentSecurityPolicy",
	"--apiallowedhosts:$ApiAllowedHostsJson"
)

Write-Host "Starting host with security overrides:" -ForegroundColor Cyan
$arguments | ForEach-Object { Write-Host "  $_" }

& $HostExePath $arguments
