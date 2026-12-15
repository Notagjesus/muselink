<#
.SYNOPSIS
Local test client for MuseLink (Project Janus).

The bearer token is read from MUSELINK_TOKEN (legacy JANUS_TOKEN also accepted) or a hidden prompt.
It is never read from a file in this package.
#>
[CmdletBinding()]
param(
    [ValidateSet('Health','Status','Capabilities','Screen','Move','Click','Scroll','Text','Key')]
    [string]$Action = 'Status',
    [string]$BaseUrl = $(if ($env:MUSELINK_URL) { $env:MUSELINK_URL } elseif ($env:JANUS_URL) { $env:JANUS_URL } else { 'http://127.0.0.1:8765' }),
    [int]$X,
    [int]$Y,
    [ValidateSet('left','right','middle')]
    [string]$Button = 'left',
    [switch]$Double,
    [int]$Delta,
    [string]$Text,
    [string]$Key,
    [string[]]$Modifiers = @(),
    [string]$OutFile = '.\screen.png'
)

$ErrorActionPreference = 'Stop'
$BaseUrl = $BaseUrl.TrimEnd('/')

function Get-Token {
    if ($env:MUSELINK_TOKEN) { return $env:MUSELINK_TOKEN }
    if ($env:JANUS_TOKEN) { return $env:JANUS_TOKEN }
    $secure = Read-Host 'MuseLink token' -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

function Invoke-Api {
    param([string]$Method, [string]$Path, [object]$Body, [switch]$NoAuth)

    $headers = @{}
    if (-not $NoAuth) { $headers.Authorization = "Bearer $(Get-Token)" }

    $params = @{
        Method = $Method
        Uri = "$BaseUrl$Path"
        Headers = $headers
        TimeoutSec = 15
    }
    if ($null -ne $Body) {
        $params.ContentType = 'application/json'
        $params.Body = ($Body | ConvertTo-Json -Compress)
    }
    Invoke-RestMethod @params
}

switch ($Action) {
    'Health' { Invoke-Api -Method Get -Path '/health' -NoAuth }
    'Status' { Invoke-Api -Method Get -Path '/status' }
    'Capabilities' { Invoke-Api -Method Get -Path '/capabilities' }
    'Screen' {
        $headers = @{ Authorization = "Bearer $(Get-Token)" }
        Invoke-WebRequest -Method Get -Uri "$BaseUrl/screen.png" -Headers $headers -OutFile $OutFile -TimeoutSec 15
        Write-Host "Saved $OutFile"
    }
    'Move' { Invoke-Api -Method Post -Path '/mouse/move' -Body @{ x = $X; y = $Y } }
    'Click' {
        $body = @{ button = $Button; double = [bool]$Double }
        if ($PSBoundParameters.ContainsKey('X')) { $body.x = $X }
        if ($PSBoundParameters.ContainsKey('Y')) { $body.y = $Y }
        Invoke-Api -Method Post -Path '/mouse/click' -Body $body
    }
    'Scroll' { Invoke-Api -Method Post -Path '/mouse/scroll' -Body @{ delta = $Delta } }
    'Text' { Invoke-Api -Method Post -Path '/keyboard/text' -Body @{ text = $Text } }
    'Key' { Invoke-Api -Method Post -Path '/keyboard/key' -Body @{ key = $Key; modifiers = $Modifiers } }
}
