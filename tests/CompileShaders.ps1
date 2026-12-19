$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ShaderCompilerCheck
{
    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IBlob
    {
        [PreserveSig] IntPtr GetBufferPointer();
        [PreserveSig] UIntPtr GetBufferSize();
    }
    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, UIntPtr length, string name, IntPtr defines,
        IntPtr include, string entry, string target, uint flags, uint effectFlags,
        out IntPtr code, out IntPtr errors);
    public static void Check(string source, string name, string entry, string profile)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(source);
        IntPtr code = IntPtr.Zero, errors = IntPtr.Zero;
        try
        {
            int hr = D3DCompile(bytes, (UIntPtr)bytes.Length, name, IntPtr.Zero, IntPtr.Zero,
                entry, profile, 1u << 11, 0, out code, out errors);
            if (hr < 0)
            {
                string message = "";
                if (errors != IntPtr.Zero)
                {
                    var blob = (IBlob)Marshal.GetObjectForIUnknown(errors);
                    message = Marshal.PtrToStringAnsi(blob.GetBufferPointer(), checked((int)blob.GetBufferSize().ToUInt64()));
                    Marshal.ReleaseComObject(blob);
                }
                throw new Exception(name + " " + profile + ": " + message);
            }
        }
        finally
        {
            if (code != IntPtr.Zero) Marshal.Release(code);
            if (errors != IntPtr.Zero) Marshal.Release(errors);
        }
    }
}
'@
$shaderDir = Join-Path $PSScriptRoot '..\src\RXShade\Shaders'
$common = Get-Content (Join-Path $shaderDir 'Common.hlsli') -Raw
$count = 0
foreach ($shader in Get-ChildItem $shaderDir -Filter '*.hlsl') {
    $vertex = $shader.Name -eq 'Fullscreen.hlsl'
    $source = Get-Content $shader.FullName -Raw
    if (!$vertex) { $source = $common + "`n" + $source }
    foreach ($model in '4_0', '5_0') {
        $profile = $(if ($vertex) { 'vs_' } else { 'ps_' }) + $model
        $entry = if ($vertex) { 'VSMain' } else { 'PSMain' }
        [ShaderCompilerCheck]::Check($source, $shader.Name, $entry, $profile)
        Write-Host "PASS $($shader.Name) $profile"
        $count++
    }
}
Write-Host "PASS: $count shader/profile compilations"
