# 一键构建：librime → 服务进程（WPF）→ TSF 文本服务（x64 + x86）→ 安装包
# 用法：pwsh ./build.ps1 [-Configuration Release] [-SkipInstaller] [-Register]
#   -Register  构建后直接在本机注册文本服务（需管理员），便于调试
param(
    [string]$Configuration = "Release",
    [switch]$SkipInstaller,
    [switch]$Register
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$out = Join-Path $root "out/app"

# 1. librime
if (-not (Test-Path (Join-Path $root "third_party/librime/x64/rime.dll"))) {
    & (Join-Path $root "scripts/fetch-librime.ps1") -Arch x64
}

# 2. 服务进程：框架依赖发布，和系统里其它 .NET 10 程序共用桌面运行时
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
dotnet publish (Join-Path $root "src/MeifengWubi/MeifengWubi.csproj") `
    -c $Configuration -r win-x64 --self-contained false `
    -p:DebugType=none -o $out
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败" }
# 框架依赖发布若带上 hostfxr，安装后 apphost 会把 {app} 当成 .NET 根目录
if (Test-Path (Join-Path $out "hostfxr.dll")) {
    throw "框架依赖发布不应输出 hostfxr.dll"
}

# 3. TSF 文本服务：64 位与 32 位程序各加载对应位数的 DLL
foreach ($platform in @("x64", "Win32")) {
    $buildDir = Join-Path $root "out/tsf-$platform"
    cmake -S (Join-Path $root "src/TextService") -B $buildDir -A $platform
    if ($LASTEXITCODE -ne 0) { throw "cmake 配置失败（$platform）" }
    cmake --build $buildDir --config $Configuration
    if ($LASTEXITCODE -ne 0) { throw "cmake 构建失败（$platform）" }
    Get-ChildItem (Join-Path $buildDir $Configuration) -Filter "MeifengWubiTSF*.dll" | Copy-Item -Destination $out -Force
}

if ($Register) {
    # 先停掉旧服务进程，再注册两份 DLL（必须管理员，否则 CLSID 仍指向 Program Files 旧版）
    Get-Process MeifengWubi -ErrorAction SilentlyContinue | Stop-Process -Force
    $dll64 = Join-Path $out "MeifengWubiTSF64.dll"
    $dll32 = Join-Path $out "MeifengWubiTSF32.dll"
    & "$env:SystemRoot\System32\regsvr32.exe" /s $dll64
    if ($LASTEXITCODE -ne 0) { throw "regsvr32 x64 失败（$LASTEXITCODE），请用管理员运行 build.ps1 -Register" }
    & "$env:SystemRoot\SysWOW64\regsvr32.exe" /s $dll32
    if ($LASTEXITCODE -ne 0) { throw "regsvr32 x86 失败（$LASTEXITCODE），请用管理员运行 build.ps1 -Register" }
    $clsidPath = "HKLM:\SOFTWARE\Classes\CLSID\{55C8F83B-3F8E-46AF-BFED-5B224BB9381A}\InprocServer32"
    $registered = (Get-ItemProperty $clsidPath)."(default)"
    if ($registered -ne $dll64) {
        Write-Warning "CLSID 仍指向：$registered"
        Write-Warning "期望：$dll64"
        throw "注册未生效：开始菜单仍会加载旧 TSF。请用管理员运行，或执行 out\install-to-program-files.bat"
    }
    Start-Process (Join-Path $out "MeifengWubi.exe") -ArgumentList "--background"
    Write-Host "已注册文本服务 → $registered"
    Write-Host "到 设置 › 时间和语言 › 语言 › 中文 › 键盘 中添加「玫枫五笔」"
}

# 4. 安装包（需要 Inno Setup 6）
if (-not $SkipInstaller) {
    $iscc = Get-Command iscc -ErrorAction SilentlyContinue
    if (-not $iscc) {
        foreach ($candidate in @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
        )) {
            if (Test-Path $candidate) { $iscc = Get-Item $candidate; break }
        }
    }
    if ($iscc) {
        # Windows PowerShell 5 的 Get-Command 没有 FullName，可执行文件路径在 Source
        $isccPath = if ($iscc.Source) { $iscc.Source } else { $iscc.FullName }
        $version = ([xml](Get-Content (Join-Path $root "src/MeifengWubi/MeifengWubi.csproj"))).Project.PropertyGroup.Version | Select-Object -First 1
        # 预发布号含连字符，不能走 /DAppVersion=1.1.7-beta（Inno 会当成减法）
        $verIss = Join-Path $root "out/version.iss"
        Set-Content -Path $verIss -Value "#define AppVersion `"$version`"" -Encoding ascii
        & $isccPath "/DSourceDir=$out" (Join-Path $root "installer/MeifengWubi.iss")
        if ($LASTEXITCODE -ne 0) { throw "安装包编译失败" }
        $built = Join-Path $root "out/MeifengWubi-setup.exe"
        $named = Join-Path $root "out/MeifengWubi-$version-setup.exe"
        if (-not (Test-Path $built)) { throw "找不到安装包 $built" }
        Move-Item $built $named -Force
    } else {
        Write-Warning "未找到 Inno Setup（ISCC.exe），跳过安装包。程序文件在 $out"
    }
}

Write-Host "完成：$out"
