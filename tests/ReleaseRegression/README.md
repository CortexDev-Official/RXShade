# Focused release regressions

Run on Windows with the .NET 10 SDK, from ShaderLab:

```powershell
dotnet run --project tests/ReleaseRegression/ReleaseRegression.csproj -c Release
```

Expected result: 46 PASS, 0 FAIL. A failed check returns exit code 1.

The project references the actual RXShade app. It checks:

- Off after manual changes restores every editable filter value and disables every effect.
- All nine preset selections notify the current IsPassthrough value exactly once.
- Each of 33 editable slider/switch properties clears the selected preset and notifies bindings.
- Repeated Off assignments stay at defaults.
- Repeated overlay Stop calls preserve both suppressed and unsuppressed state, clear the target and visible flag, leave no window, reset the output ID, and stop tracking.

MainViewModel and RenderEngine constructors are bypassed with RuntimeHelpers.GetUninitializedObject. Only real FilterSettings and its actual private view-model Changed handler are wired. IsRunning remains false, so settings changes cannot start capture. Reset checks assign ActivePreset = Off, the same setter path used by ResetFiltersCommand; command construction and UI clicking are not tested.

OverlayController construction is also bypassed. Its timer is never started, no real window exists, and output ID -1 prevents engine calls. A harmless target with a zero handle is only used to check reference clearing; no target methods are invoked. These fixtures are intentionally not disposed because their constructor-owned fields are absent. The inspected production classes have no finalizers.

No preferences, GPU device, capture session, app window, user input, or screen access is used. This does not cover actual window disposal, capture restart, or GPU rendering. Reflection field names intentionally make incompatible production changes fail loudly.

The pre-fix code is expected to fail the Off-after-edit reset, preset notifications, and suppressed Stop checks. No baseline source rewriting is performed.
