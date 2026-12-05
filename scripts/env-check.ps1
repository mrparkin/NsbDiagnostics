# Prints what this machine can run (OS, RAM, GPU/VRAM) and which tools are installed.
# Paste the output back if you want help choosing a model size.
Write-Host "== OS =="
[System.Environment]::OSVersion.VersionString
Write-Host "== CPU =="
(Get-CimInstance Win32_Processor | Select-Object -First 1).Name
Write-Host "== RAM =="
"{0:N1} GB" -f ((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
Write-Host "== GPU =="
if (Get-Command nvidia-smi -ErrorAction SilentlyContinue) {
    nvidia-smi --query-gpu=name,memory.total --format=csv,noheader
} else {
    Get-CimInstance Win32_VideoController | ForEach-Object { $_.Name }
    Write-Host "(no nvidia-smi: VRAM above is not reported reliably - check Task Manager > Performance > GPU)"
}
Write-Host "== Tools =="
foreach ($t in "dotnet", "docker", "ollama", "git", "python") {
    if (Get-Command $t -ErrorAction SilentlyContinue) { "{0,-8} {1}" -f $t, ((& $t --version 2>&1) | Select-Object -First 1) }
    else { "{0,-8} MISSING" -f $t }
}
