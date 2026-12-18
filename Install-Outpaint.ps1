# Reinstall the optional, per-user NVIDIA inference engine on Windows x64.
# This installer never reads the image library or login settings.
[CmdletBinding()]
param([string]$TorchWheel = '')
$ErrorActionPreference='Stop'
$root=Join-Path $env:LOCALAPPDATA 'PixDesk\Outpaint'
$model=Join-Path $root 'model'
$venv=Join-Path $root 'env'
$py=Join-Path $venv 'Scripts\python.exe'
$rev='115134f363124c53c7d878647567d04daf26e41e'
$repo="https://huggingface.co/diffusers/stable-diffusion-xl-1.0-inpainting-0.1/resolve/$rev"
$hash='3a01f0b64c10a82d444d9fd06b3e8c567b1158b76b2764b8f51bfd8f535064b0'
$torch="torch @ https://download.pytorch.org/whl/cu128/torch-2.9.1%2Bcu128-cp312-cp312-win_amd64.whl#sha256=$hash"
if($TorchWheel){
    if((Get-FileHash -LiteralPath $TorchWheel).Hash -ne $hash){throw 'Unexpected PyTorch wheel SHA-256'}
    $torch=(Resolve-Path -LiteralPath $TorchWheel).Path
}
$null=Get-Command uv.exe
if(!(Test-Path -LiteralPath $py)){
    uv.exe venv $venv --python 3.12
    if($LASTEXITCODE){throw 'Python setup failed'}
}
uv.exe pip install --no-cache --python $py --index-url https://pypi.org/simple 'diffusers==0.36.0' 'transformers==4.57.6' 'accelerate==1.12.0' 'pillow>=11' 'numpy<2.4' 'safetensors' $torch
if($LASTEXITCODE){throw 'Engine setup failed'}
& $py -I -c 'import torch; from diffusers import StableDiffusionXLInpaintPipeline; print(torch.cuda.get_device_name()); print(torch.ones(1,device="cuda").item())'
if($LASTEXITCODE){throw 'CUDA test failed'}
$manifest=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'OutpaintFiles.json') -Raw | ConvertFrom-Json
foreach($entry in $manifest.PSObject.Properties){
    $name=$entry.Name
    if($name -notmatch '^[a-z0-9_]+(/[a-z0-9_]+)?(\.[a-z0-9_]+)+$'){throw 'Invalid manifest path'}
    $file=Join-Path $model $name
    if((Test-Path -LiteralPath $file) -and (Get-FileHash -LiteralPath $file).Hash -eq $entry.Value){continue}
    $null=New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force
    Write-Host "Downloading $name"
    $temp="$file.download"
    curl.exe -fL --retry 4 --continue-at - --output $temp "$repo/$name"
    if($LASTEXITCODE){throw "Download failed for $name"}
    if((Get-FileHash -LiteralPath $temp).Hash -ne $entry.Value){
        Remove-Item -LiteralPath $temp
        throw "Invalid SHA-256 for $name"
    }
    Move-Item -LiteralPath $temp -Destination $file -Force
}
Write-Host 'PixDesk local engine ready.'
