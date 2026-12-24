[CmdletBinding()]
param(
    [string]$StandaloneRemote = "ddh-standalone",
    [string]$StandaloneSlug = "imztm123/DeepDungeonHelper",
    [string]$StandaloneUrl = "https://github.com/imztm123/DeepDungeonHelper.git",
    [string]$Prefix = "DeepDungeonHelper"
)

$ErrorActionPreference = "Stop"

function Invoke-Git {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$GitArgs)
    & git @GitArgs
    if ($LASTEXITCODE -ne 0) {
        throw "git $($GitArgs -join ' ') failed with exit code $LASTEXITCODE"
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if (-not (Test-Path -LiteralPath (Join-Path $repoRoot ".git"))) {
        throw "未找到主库 .git 目录：$repoRoot"
    }

    $dirty = @(& git status --porcelain)
    if ($LASTEXITCODE -ne 0) {
        throw "读取主库工作区状态失败。"
    }
    if ($dirty.Count -gt 0) {
        throw "主库工作区有未提交改动，请先提交并清理后再同步：`n$($dirty -join "`n")"
    }

    $branch = (& git branch --show-current).Trim()
    if ($branch -ne "main") {
        throw "当前分支为 '$branch'；同步脚本只在主库 main 分支执行。"
    }
    $originUrl = (& git remote get-url origin 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($originUrl)) {
        throw "主库缺少 origin 远端。"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $repoRoot $Prefix) -PathType Container)) {
        throw "未找到子树目录：$Prefix"
    }

    Write-Host "[1/2] 推送主库 origin main ..."
    Invoke-Git push origin main

    $remoteNames = @(& git remote)
    if ($remoteNames -notcontains $StandaloneRemote) {
        $gh = Get-Command gh -ErrorAction SilentlyContinue
        if (-not $gh) {
            throw @"
独立远端 '$StandaloneRemote' 尚未配置，且 PATH 中没有 GitHub CLI (gh)。
请先手工执行：
  gh auth login
  gh repo create $StandaloneSlug --public --description "深宫引路人（Deep Dungeon Helper）独立仓库"
  git remote add $StandaloneRemote $StandaloneUrl
然后重新运行：powershell -ExecutionPolicy Bypass -File .\scripts\sync-ddh-repo.ps1
"@
        }
        & gh auth status *> $null
        if ($LASTEXITCODE -ne 0) {
            throw @"
独立远端 '$StandaloneRemote' 尚未配置，且 gh 未登录。
请先执行：
  gh auth login
  gh repo create $StandaloneSlug --public --description "深宫引路人（Deep Dungeon Helper）独立仓库"
  git remote add $StandaloneRemote $StandaloneUrl
然后重新运行本脚本。
"@
        }
        & gh repo view $StandaloneSlug *> $null
        if ($LASTEXITCODE -ne 0) {
            Write-Host "创建公开独立仓库 $StandaloneSlug ..."
            & gh repo create $StandaloneSlug --public --description "深宫引路人（Deep Dungeon Helper）独立仓库"
            if ($LASTEXITCODE -ne 0) {
                throw "创建独立仓库 $StandaloneSlug 失败。"
            }
        }
        Invoke-Git remote add $StandaloneRemote $StandaloneUrl
    }
    else {
        $existingUrl = (& git remote get-url $StandaloneRemote).Trim()
        if (($existingUrl -replace '\.git$', '') -ne ($StandaloneUrl -replace '\.git$', '')) {
            throw "独立远端 '$StandaloneRemote' 当前指向 $existingUrl，与预期 $StandaloneUrl 不一致。"
        }
    }

    Write-Host "[2/2] 使用 git subtree 从主库 $Prefix/ 同步到 $StandaloneRemote main ..."
    Invoke-Git subtree push "--prefix=$Prefix" $StandaloneRemote main
    Write-Host "同步完成：主库 origin main 与独立仓库 $StandaloneRemote main 已更新。"
}
finally {
    Pop-Location
}
