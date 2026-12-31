param(
    [string]$ProjectRoot = (Split-Path $PSScriptRoot -Parent),
    [string]$UnityEditorRoot = 'D:\Unity\2022.3.53f1c1\Editor'
)

$ErrorActionPreference = 'Stop'

$dataDir = Join-Path $UnityEditorRoot 'Data'
$dotnet = Join-Path $dataDir 'NetCoreRuntime\dotnet.exe'
$csc = Join-Path $dataDir 'DotNetSdkRoslyn\csc.dll'
$mono = Join-Path $dataDir 'MonoBleedingEdge\bin\mono.exe'

if (!(Test-Path $dotnet) -or !(Test-Path $csc) -or !(Test-Path $mono)) {
    throw "Unity toolchain not found under $UnityEditorRoot"
}

$tempDir = Join-Path $env:TEMP ('MLog_Verify_' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tempDir | Out-Null

function Invoke-Csc {
    param(
        [string]$Label,
        [string]$OutPath,
        [string]$Target,
        [string[]]$Files,
        [string[]]$Refs,
        [string[]]$Defines,
        [bool]$Unsafe = $false
    )

    $rsp = "$OutPath.rsp"
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add("-target:$Target")
    $lines.Add('-langversion:9.0')
    $lines.Add('-nullable:disable')
    $lines.Add('-warn:4')
    $lines.Add('-warnaserror+')
    if ($Unsafe) { $lines.Add('-unsafe+') }
    $lines.Add('-nostdlib+')
    $lines.Add("-out:`"$OutPath`"")
    foreach ($d in $Defines) { $lines.Add("-define:$d") }
    foreach ($r in $Refs) { if (Test-Path $r) { $lines.Add("-r:`"$r`"") } }
    foreach ($f in $Files) { $lines.Add("`"$f`"") }

    [IO.File]::WriteAllLines($rsp, $lines, [Text.UTF8Encoding]::new($false))
    $out = & $dotnet $csc -noconfig "@$rsp" 2>&1
    if ($LASTEXITCODE -ne 0) {
        Write-Host "=== COMPILE FAILED: $Label ==="
        $out | ForEach-Object { Write-Host $_ }
        throw "Compilation failed for $Label"
    }

    Write-Host "OK [$Label]: $($Files.Count) files, 0 errors"
}

try {
    $rtFiles = Get-ChildItem -Path (Join-Path $ProjectRoot 'Assets\MMapLogger\Runtime') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
    $edFiles = Get-ChildItem -Path (Join-Path $ProjectRoot 'Assets\MMapLogger\Editor') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
    $labRtFiles = Get-ChildItem -Path (Join-Path $ProjectRoot 'Assets\MMapLoggerLab\Scripts') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
    $labEdFiles = Get-ChildItem -Path (Join-Path $ProjectRoot 'Assets\MMapLoggerLab\Editor') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
    $editTests = Get-ChildItem -Path (Join-Path $ProjectRoot 'Assets\MMapLoggerLab\Tests\EditMode') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }
    $playTests = Get-ChildItem -Path (Join-Path $ProjectRoot 'Assets\MMapLoggerLab\Tests\PlayMode') -Filter '*.cs' -Recurse | ForEach-Object { $_.FullName }

    $unityRtRefs = @(
        "$dataDir\Managed\UnityEngine\UnityEngine.CoreModule.dll",
        "$dataDir\Managed\UnityEngine\UnityEngine.IMGUIModule.dll",
        "$dataDir\Managed\UnityEngine\UnityEngine.TextRenderingModule.dll",
        "$dataDir\Managed\UnityEngine\UnityEngine.InputLegacyModule.dll"
    )
    $unityEdRefs = $unityRtRefs + @(
        "$dataDir\Managed\UnityEditor.dll",
        "$dataDir\Managed\UnityEditor.CoreModule.dll"
    )

    $ns21Base = @(
        "$dataDir\NetStandard\ref\2.1.0\netstandard.dll",
        "$dataDir\NetStandard\compat\2.1.0\shims\netstandard\mscorlib.dll",
        "$dataDir\NetStandard\compat\2.1.0\shims\netstandard\System.dll",
        "$dataDir\NetStandard\compat\2.1.0\shims\netstandard\System.Core.dll",
        "$dataDir\NetStandard\compat\2.1.0\shims\netstandard\System.IO.Compression.dll",
        "$dataDir\NetStandard\compat\2.1.0\shims\netstandard\System.IO.Compression.FileSystem.dll"
    )

    $net4xDir = "$dataDir\MonoBleedingEdge\lib\mono\unityjit-win32"
    $net4xBase = @(
        "$net4xDir\mscorlib.dll",
        "$net4xDir\System.dll",
        "$net4xDir\System.Core.dll",
        "$net4xDir\System.IO.Compression.dll",
        "$net4xDir\System.IO.Compression.FileSystem.dll",
        "$net4xDir\Facades\netstandard.dll"
    )

    $nunitDll = (Get-ChildItem -Path (Join-Path $ProjectRoot 'Library\PackageCache') -Filter 'nunit.framework.dll' -Recurse | Select-Object -First 1).FullName

    # 1) Runtime 多矩阵全环境编译校验 (.NET Standard 2.1 + .NET Framework 4.x, Win + Android, Editor + Player)
    $nsEdDir = Join-Path $tempDir 'ns21_ed'; New-Item -ItemType Directory -Path $nsEdDir | Out-Null
    $nsEdRt = Join-Path $nsEdDir 'Nova.MMapLogger.dll'
    Invoke-Csc -Label 'Runtime/NS21/Editor-Win' -OutPath $nsEdRt -Target 'library' -Files $rtFiles -Refs ($ns21Base + $unityRtRefs) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','ENABLE_LEGACY_INPUT_MANAGER','NET_STANDARD_2_1','NETSTANDARD2_1') -Unsafe $true
    Invoke-Csc -Label 'Runtime/NS21/Player-Win-NewInput' -OutPath (Join-Path $tempDir 'rt_ns_win.dll') -Target 'library' -Files $rtFiles -Refs ($ns21Base + $unityRtRefs) -Defines @('UNITY_2022_3','UNITY_STANDALONE_WIN','ENABLE_INPUT_SYSTEM','NET_STANDARD_2_1','NETSTANDARD2_1') -Unsafe $true
    Invoke-Csc -Label 'Runtime/NS21/Player-Android' -OutPath (Join-Path $tempDir 'rt_ns_and.dll') -Target 'library' -Files $rtFiles -Refs ($ns21Base + $unityRtRefs) -Defines @('UNITY_2022_3','UNITY_ANDROID','ENABLE_LEGACY_INPUT_MANAGER','NET_STANDARD_2_1','NETSTANDARD2_1') -Unsafe $true
    Invoke-Csc -Label 'Runtime/NET4x/Player-Win-IL2CPP' -OutPath (Join-Path $tempDir 'rt_4x_win.dll') -Target 'library' -Files $rtFiles -Refs ($net4xBase + $unityRtRefs) -Defines @('UNITY_2022_3','UNITY_STANDALONE_WIN','ENABLE_IL2CPP','ENABLE_LEGACY_INPUT_MANAGER','NET_4_6','NET_UNITY_4_8') -Unsafe $true
    Invoke-Csc -Label 'Runtime/NET4x/Player-Android-IL2CPP' -OutPath (Join-Path $tempDir 'rt_4x_and.dll') -Target 'library' -Files $rtFiles -Refs ($net4xBase + $unityRtRefs) -Defines @('UNITY_2022_3','UNITY_ANDROID','ENABLE_IL2CPP','ENABLE_LEGACY_INPUT_MANAGER','NET_4_6','NET_UNITY_4_8') -Unsafe $true

    $net4xOutDir = Join-Path $tempDir 'net4x_run'; New-Item -ItemType Directory -Path $net4xOutDir | Out-Null
    $net4xEdRt = Join-Path $net4xOutDir 'Nova.MMapLogger.dll'
    Invoke-Csc -Label 'Runtime/NET4x/Editor-Win' -OutPath $net4xEdRt -Target 'library' -Files $rtFiles -Refs ($net4xBase + $unityRtRefs) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','NET_4_6','NET_UNITY_4_8') -Unsafe $true

    # 2) Editor & Lab 程序集校验 (NS21 + NET4x)
    $edNsDll = Join-Path $nsEdDir 'Nova.MMapLogger.Editor.dll'
    Invoke-Csc -Label 'Editor/NS21' -OutPath $edNsDll -Target 'library' -Files $edFiles -Refs ($ns21Base + $unityEdRefs + @($nsEdRt)) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','NET_STANDARD_2_1')
    $ed4xDll = Join-Path $net4xOutDir 'Nova.MMapLogger.Editor.dll'
    Invoke-Csc -Label 'Editor/NET4x' -OutPath $ed4xDll -Target 'library' -Files $edFiles -Refs ($net4xBase + $unityEdRefs + @($net4xEdRt)) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','NET_4_6','NET_UNITY_4_8')

    $labRtDll = Join-Path $net4xOutDir 'Nova.MMapLogger.TestFixtures.dll'
    Invoke-Csc -Label 'LabRuntime/NET4x' -OutPath $labRtDll -Target 'library' -Files $labRtFiles -Refs ($net4xBase + $unityRtRefs + @($net4xEdRt)) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','NET_4_6','NET_UNITY_4_8')
    Invoke-Csc -Label 'LabEditor/NET4x' -OutPath (Join-Path $net4xOutDir 'Nova.MMapLogger.TestFixtures.Editor.dll') -Target 'library' -Files $labEdFiles -Refs ($net4xBase + $unityEdRefs + @($net4xEdRt, $ed4xDll, $labRtDll)) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','NET_4_6','NET_UNITY_4_8')

    # 3) 公开 API 契约校验（仅 using Nova; 即可完成核心日志输出与级别切换）
    $contractCs = Join-Path $tempDir 'PublicContract.cs'
    @'
using System;
using Nova;
using Nova.MLog;

public static class PublicApiContract
{
    public static void Verify()
    {
        Log.MinLevel = LogLevel.Debug;
        Log.ApplyConfig(new MLogConfig { MinLevel = LogLevel.Info, EnableConsoleOverlay = false });
        Log.Trace("t");
        Log.Debug("d {0}", 1);
        Log.Info("i {0} {1}", "a", 2.5f);
        Log.Warning("w {0} {1} {2}", true, 'c', 99L);
        Log.Error("e {0} {1} {2} {3}", 1, 2, 3, 4);
        Log.Fatal("f {0} {1} {2} {3} {4} {5}", 1, 2, 3, 4, 5, 6);
        Log.Exception(new Exception("boom"), "ctx");
        Log.Flush();
        Log.SetConsoleVisible(false);
        Log.RegisterCommand("ping", "Ping test", () => { });
        Log.RegisterCommand("echo", "Echo args", args => { _ = args.Length; });
        Log.ExecuteCommand("ping");
        Log.UnregisterCommand("ping");
        string dir = Log.LogDirectory;
        string cur = Log.CurrentLogFilePath;
        _ = dir + cur;
    }
}
'@ | Set-Content -Path $contractCs -Encoding UTF8
    Invoke-Csc -Label 'ApiContract/NS21' -OutPath (Join-Path $tempDir 'contract_ns.dll') -Target 'library' -Files @($contractCs) -Refs ($ns21Base + $unityRtRefs + @($nsEdRt)) -Defines @('UNITY_2022_3','NET_STANDARD_2_1')
    Invoke-Csc -Label 'ApiContract/NET4x' -OutPath (Join-Path $tempDir 'contract_4x.dll') -Target 'library' -Files @($contractCs) -Refs ($net4xBase + $unityRtRefs + @($net4xEdRt)) -Defines @('UNITY_2022_3','NET_4_6','NET_UNITY_4_8')

    # 4) 编译并运行全部 EditMode 单元测试
    $testDll = Join-Path $net4xOutDir 'Nova.MMapLogger.Tests.EditMode.dll'
    Invoke-Csc -Label 'Tests.EditMode/NET4x' -OutPath $testDll -Target 'library' -Files $editTests -Refs ($net4xBase + $unityEdRefs + @($net4xEdRt, $ed4xDll, $labRtDll, $nunitDll)) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','UNITY_INCLUDE_TESTS','NET_4_6','NET_UNITY_4_8') -Unsafe $true

    $testRunnerUnityDll = (Get-ChildItem -Path (Join-Path $ProjectRoot 'Library\ScriptAssemblies') -Filter 'UnityEngine.TestRunner.dll' -ErrorAction SilentlyContinue | Select-Object -First 1).FullName
    if ($testRunnerUnityDll -and (Test-Path $testRunnerUnityDll)) {
        Invoke-Csc -Label 'Tests.PlayMode/NET4x' -OutPath (Join-Path $net4xOutDir 'Nova.MMapLogger.Tests.PlayMode.dll') -Target 'library' -Files $playTests -Refs ($net4xBase + $unityRtRefs + @($net4xEdRt, $labRtDll, $nunitDll, $testRunnerUnityDll)) -Defines @('UNITY_2022_3','UNITY_EDITOR','UNITY_EDITOR_WIN','UNITY_INCLUDE_TESTS','NET_4_6','NET_UNITY_4_8')
    }

    Copy-Item $nunitDll $net4xOutDir
    Copy-Item "$dataDir\Managed\UnityEngine\UnityEngine.CoreModule.dll" $net4xOutDir
    Copy-Item "$dataDir\Managed\UnityEngine\UnityEngine.IMGUIModule.dll" $net4xOutDir

    $runnerCs = Join-Path $tempDir 'Runner.cs'
    @'
using System;
using System.Reflection;
using NUnit.Framework;

public static class Runner
{
    public static int Main(string[] args)
    {
        Assembly asm = Assembly.LoadFrom(args[0]);
        int passed = 0, failed = 0;
        foreach (Type t in asm.GetTypes())
        {
            if (!t.IsPublic || t.IsAbstract) continue;
            foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.GetCustomAttribute<TestAttribute>() == null) continue;
                object inst = Activator.CreateInstance(t);
                try
                {
                    m.Invoke(inst, null);
                    Console.WriteLine("PASS: " + t.Name + "." + m.Name);
                    passed++;
                }
                catch (TargetInvocationException tie)
                {
                    Console.WriteLine("FAIL: " + t.Name + "." + m.Name + " -> " + tie.InnerException);
                    failed++;
                }
            }
        }
        Console.WriteLine("Summary: " + passed + " passed, " + failed + " failed.");
        return failed == 0 ? 0 : 1;
    }
}
'@ | Set-Content -Path $runnerCs -Encoding UTF8

    $runnerExe = Join-Path $net4xOutDir 'Runner.exe'
    Invoke-Csc -Label 'TestRunner' -OutPath $runnerExe -Target 'exe' -Files @($runnerCs) -Refs ($net4xBase + @($nunitDll)) -Defines @('NET_4_6')

    & $mono $runnerExe $testDll
    if ($LASTEXITCODE -ne 0) {
        throw "Unit tests failed with exit code $LASTEXITCODE"
    }

    Write-Host "`nALL CHECKS & TESTS PASSED!"
}
finally {
    Remove-Item -Path $tempDir -Recurse -Force -ErrorAction SilentlyContinue
}
