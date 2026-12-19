# Synthetic live capture smoke test

This standalone executable references the RXShade project and exercises the real Windows Graphics Capture -> RenderEngine -> Presenter chain.

```powershell
dotnet build tests/CaptureSmoke/CaptureSmoke.csproj -c Release
& tests/CaptureSmoke/bin/Release/net10.0-windows10.0.22621.0/win-x64/CaptureSmoke.exe
```

Run from the ShaderLab directory in an interactive Windows desktop session. Build without other agents/builds running. To use an already built Release RXShade without rebuilding it, add `-p:BuildProjectReferences=false` to the build command; this tests that existing binary, not uncompiled source changes.

The source is an owned 640x360 Win32 window animated by a separate GraphicsDevice and Presenter. Source and output windows remain at -16000,-16000, never activate, and are checked against virtual desktop bounds before being shown. No window enumeration, user input, desktop capture, Roblox capture, application startup, or preference persistence is used.

Normal and DirectComposition output paths are tested separately, with exactly one output and no preview. Every preset, including Off, must deliver and render at least three new frames. Tests also check actual presentation path, dimensions, output count, pass count, RenderFailed, and unexpected source closure. Each preset gets six seconds. Capture is stopped and every owned device/window is disposed on success or failure.

Exit codes: 0 = all 18 cases passed; 1 = failure; 2 = WGC unavailable. Some sessions suppress off-screen DWM/WGC delivery. Zero frames is a failure, never a pass, and the test never moves its windows on-screen as a workaround.

This test checks real synthetic capture/render integration, not output pixel correctness, on-screen overlay alignment, performance, or Roblox compatibility. Use RXShade's original --selftest separately for Roblox and --rendertest for image correctness. Existing app error paths may write the normal RXShade diagnostic log; this harness does not read or save user settings.
