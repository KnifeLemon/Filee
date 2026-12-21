<#
.SYNOPSIS
  Disabled in Juanvert (fork pribadi Juan).

.DESCRIPTION
  Upstream, this script copied every pinned engine download to the upstream mirror bucket so the app and
  build/fetch-engines.ps1 could fall back to it when a pinned URL failed. Juanvert has no mirror and no
  optional engine downloads: engines.json pins rhwp and vcruntime only, fetched at build time from their
  pinned URLs with SHA-256 verification (build/fetch-engines.ps1), and a failed pinned URL fails the fetch.

  This stub stays so nothing can accidentally upload to upstream infrastructure. Delete the file outright
  if the fork no longer needs the placeholder.
#>
[CmdletBinding()]
param(
    [string[]]$Only = @(),
    [switch]$WhatIf
)

$ErrorActionPreference = 'Stop'
throw 'mirror-engines.ps1 is disabled in Juanvert: there is no engine mirror and no optional engine download. See build/fetch-engines.ps1.'
