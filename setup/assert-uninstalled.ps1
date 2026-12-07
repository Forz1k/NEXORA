function Assert-NexoraUninstalled {
    param([string]$InstallDirectory, [string]$Registration, [string]$Shortcut)
    # Both callers install into a fresh, dedicated directory under their own output root.
    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $remaining = @(
            foreach ($path in @($InstallDirectory, $Registration, $Shortcut)) {
                if (Test-Path -LiteralPath $path -ErrorAction Stop) { $path }
            }
        )
        if ($remaining.Count -eq 0) { return }
        Start-Sleep -Milliseconds 250
    } while ($deadline.Elapsed.TotalSeconds -lt 15)
    throw ("Uninstall left the following test installation paths: " + ($remaining -join ', '))
}
