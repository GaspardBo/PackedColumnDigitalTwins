# PackedColumn

## Description (WIP)
CAPE-OPEN Unit Operation for building Digital Twins of Packed Columns using Neural Nets and manufacturer data.

## Requirements, Build & Installation

### 1. Requirements

The following software and components are required to build and use the Packed Column Twin CAPE-OPEN Unit Operation.

#### Development requirements

- **Microsoft Visual Studio** – with the .NET desktop development workload installed.
- **.NET Framework 4.8** – the target framework of the Visual Studio project.
- **MOSE CAPE-OPEN .NET Toolkit** – required for implementing the CAPE-OPEN interfaces and unit operation functionality.
- **PackingLibrary** – the packing manager class library used to load and query the packing data. It must target .NET Framework 4.x or .NET Standard 2.0, and the same platform as the unit operation.
- **Windows** – required for COM registration and execution within a compatible Process Modelling Environment (PME).

#### Runtime requirements

- A CAPE-OPEN-compliant Process Modelling Environment (PME).
- The .NET Framework 4.8 runtime.
- The MOSE Toolkit and `PackingLibrary` dependencies, shipped in the same folder as the unit operation DLL.
- Matching process architecture (x86 or x64) between the unit operation and the PME.
- Administrator rights for installing and uninstalling (COM registration).

### 2. Solution Layout

The `Packings` data folder sits next to the project folder, in the solution folder:

```text
Solution\
  Packings\                 packing data (library.json and one folder per packing family)
    library.json
    <FamilyA>\...           packing.json files
    <FamilyB>\...
  PackedColumn\             the unit operation project
    PackedColumn.csproj
    install.bat
    uninstall.bat
  PackingLibrary\           the packing manager class library
```

The file paths inside the packing JSON files are relative, so the directory structure of `Packings` must be preserved exactly when it is copied to the output.

### 3. Build Instructions

1. Clone or download this repository.
2. Open the solution (`.sln`) in Microsoft Visual Studio.
3. Ensure that all required MOSE Toolkit references and dependencies are available, and that `PackingLibrary` is referenced (project reference, or a DLL reference with **Copy Local** set to *True*).
4. Select the build configuration:
   - `Release` for deployment.
   - `Debug` for development and debugging.
5. Select the target platform to match the intended PME. `AnyCPU` (with *Prefer 32-bit* unchecked) works for both bitnesses if all dependencies are AnyCPU. Otherwise build separate `x86` and `x64` packages.
6. Run **Build → Clean Solution**, then **Build → Rebuild Solution**. Cleaning first ensures that packing files deleted from the source are not left behind in the output.

#### Post-build event

The project uses a post-build event (Project Properties → Build Events) that copies the `Packings` tree into the output folder and, for Release builds only, the install and uninstall scripts:

```cmd
if exist "$(TargetDir)Packings" rmdir /s /q "$(TargetDir)Packings"
xcopy /e /i /y "$(ProjectDir)..\Packings" "$(TargetDir)Packings\"
if "$(ConfigurationName)"=="Release" copy /y "$(ProjectDir)install.bat" "$(TargetDir)"
if "$(ConfigurationName)"=="Release" copy /y "$(ProjectDir)uninstall.bat" "$(TargetDir)"
```

If an `xcopy` or `copy` error appears as "exited with code N" in the Error List, read the Output window for the path that failed.

#### Build output

After a Release build, `bin/Release/` is the complete package:

```text
bin\Release\
  PackedColumnTwin.dll
  PackingLibrary.dll
  (MOSE Toolkit and other dependency DLLs)
  Packings\
    library.json
    <family folders>\...
  install.bat
  uninstall.bat
```

`.pdb` files are optional and can be left out of the distributed package.

#### Creating a distributable package

1. Copy the contents of `bin/Release/` into a folder named `PackedColumn`.
2. Compress the folder with Windows Explorer (*Send to → Compressed (zipped) folder*) so that the folder structure is preserved.

#### Development registration (optional)

For development, the project can be registered automatically after each Debug build with an additional post-build event. For a 64-bit .NET Framework installation:

```cmd
"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe" "$(TargetPath)" /codebase
```

For a 32-bit registration:

```cmd
"C:\Windows\Microsoft.NET\Framework\v4.0.30319\RegAsm.exe" "$(TargetPath)" /codebase
```

Visual Studio must be run as administrator if registry permissions require elevation. This is a development convenience only. Distributed builds are registered with `install.bat` (see below).

The assembly implements COM registration callbacks to register the CAPE-OPEN component categories and associated component metadata.

### 4. Installation

The unit operation must be registered as a COM component before it can be discovered and used by a CAPE-OPEN-compliant PME.

#### 4.1 Using install.bat (recommended)

1. Unblock the downloaded zip file first (right-click → Properties → *Unblock*), otherwise Windows may block the DLLs from loading.
2. Extract the package to a **permanent** location, for example `C:\Program Files\PackedColumn` or `C:\Tools\PackedColumn`. The registry stores the full path to the DLL, so the folder cannot be moved afterwards without re-registering.
3. Right-click `install.bat` and choose **Run as administrator**.
4. Check the output for errors.

`install.bat` registers the assembly with both the 64-bit and the 32-bit `RegAsm`, so that a PME of either bitness can find it. A warning that the assembly is not signed is harmless.

#### 4.2 Manual COM Registration

Open **Command Prompt as Administrator** and execute the appropriate command.

**64-bit registration:**

```cmd
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe "C:\Path\To\PackedColumnTwin.dll" /codebase
```

**32-bit registration:**

```cmd
C:\Windows\Microsoft.NET\Framework\v4.0.30319\RegAsm.exe "C:\Path\To\PackedColumnTwin.dll" /codebase
```

Replace the DLL path with the actual location of the assembly. The `/codebase` option registers the assembly location in the Windows registry, so the DLL and its dependencies are loaded from that folder.

#### 4.3 CAPE-OPEN Metadata Registration

During COM registration, the unit operation's registration callback reads the assembly-level `CapeOpenUnitInfoAttribute` attributes and registers the component metadata.

For example:

```csharp
[assembly: CapeOpenUnitInfoAttribute(
    CapeOpenUnitInfoEnum.Name,
    "Packed Column Twin")]

[assembly: CapeOpenUnitInfoAttribute(
    CapeOpenUnitInfoEnum.Description,
    "Digital twin for packed column simulation")]
```

This information is registered under the component's `CapeDescription` registry key.

The registration callback also registers the CAPE-OPEN component categories required for PME discovery.

#### 4.4 Verify Installation

After registration:

1. Open the target Process Modelling Environment.
2. Locate the available CAPE-OPEN Unit Operations.
3. Find **Packed Column Twin** in the component list.
4. Add the unit operation to a flowsheet and connect the streams.
5. Open the unit's edit dialog and verify that every packing family and packing from the shipped library is listed.
6. Run a calculation.
7. Save and reopen the flowsheet, and verify that the parameters, the packing selection and the results are restored.

If the unit operation does not appear, verify the COM registration, CAPE-OPEN component categories, architecture compatibility (x86/x64 match with the PME) and that all dependency DLLs are in the same folder as the unit operation DLL.

### 5. Uninstallation / COM Unregistration

To remove the unit operation from the system, close any running PME instances, then right-click `uninstall.bat` and choose **Run as administrator**. The script unregisters the assembly from both the 64-bit and the 32-bit registry views.

To unregister manually from an elevated Command Prompt:

**64-bit unregistration:**

```cmd
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe "C:\Path\To\PackedColumnTwin.dll" /unregister
```

**32-bit unregistration:**

```cmd
C:\Windows\Microsoft.NET\Framework\v4.0.30319\RegAsm.exe "C:\Path\To\PackedColumnTwin.dll" /unregister
```

The assembly's `ComUnregisterFunction` callback removes the custom CAPE-OPEN registry entries, including:

- CAPE-OPEN Unit Operation component category.
- CAPE-OPEN Object component category.
- CAPE-OPEN component description metadata (`CapeDescription`).

RegAsm removes the standard COM registration entries that it manages.

After successful unregistration, the unit operation should no longer be discoverable by the PME.

**Important:** Unregister the assembly before deleting or moving the DLL, since RegAsm needs to load the assembly to execute its unregistration callback. The same applies when upgrading to a version installed in a different folder: run the old `uninstall.bat` first.

### 6. Packing Library

The packing data is read from the `Packings` folder installed next to the unit operation DLL.

- The `PackingLibraryPath` parameter defaults to `Packings\library.json` next to the DLL.
- The `Packings` directory tree must stay intact, because the paths inside the JSON files are relative.
- If a saved flowsheet stores a library path that does not exist on the current machine (for example because the flowsheet was created elsewhere), the unit falls back to the library shipped with the DLL.
- Saved flowsheets identify the selected packing by its **ID**. Keep packing IDs stable between releases, otherwise saved flowsheets will no longer find their packing.

### 7. Saving and Loading Flowsheets

The unit operation implements COM persistence (`IPersistStream` and `IPersistStreamInit`), so the PME can save and restore it with the flowsheet. The following is stored:

- All input and result parameter values.
- The packing library path and the solute name.
- The ID of the selected packing.

Values are stored by name in a versioned stream format, so parameters can be added in later versions and older flowsheets will still load. After a flowsheet is loaded, the unit is marked as not yet validated, so the PME revalidates and recalculates it.

### 8. Deployment Notes

- Ensure that the registered DLL remains at the location specified during COM registration.
- Ship every DLL from `bin/Release/` together, including `PackingLibrary.dll` and the MOSE Toolkit dependencies, and keep them in the same folder as the unit operation DLL.
- Use the same architecture as the target PME (x86 or x64).
- Register the assembly again whenever its installation location changes.
- Avoid registering multiple copies of the same CLSID from different locations.
- Do not change the CLSID of the unit operation between releases, otherwise flowsheets saved with older versions will no longer find the unit.
- Close the PME before replacing or unregistering the DLL.
- If a dependency has already been loaded by the PME in a different version, loading can fail with `MissingMethodException` or `FileLoadException`. If the unit works in one PME but not another, check the dependency versions first.

## Billet model
The billet model is an interpretable empirical model for the hydraulic and mass transfer behaviour of packed columns. It uses a set of 6 constants to fit different packings.
### Inputs:
#### Packing inputs
- $C_S$ loading point constant
- $C_{Fl}$ flooding point constant
- $C_h$ liquid holdup constant
- $C_{P,0}$ pressure drop constant
- $C_{L}$ liquid mass transfer constant
- $C_V$ gas mass transfer constant
- $d_p$ nominal packing size [$m$]
- $N$ packing element density [$m^{-3}$]
- $a$ specific surface area [$m^2 \ m^{-3}$]
- $\varepsilon$ void fraction 

#### Column inputs
- $d$ diameter $m$
- $H$ packing height $m$

#### Stream and material inputs
- $L$ Mass flow of liquid [$kg \ s^{-1}$]
- $V$ Mass flow of gas or vapour [$kg \ s^{-1}$]
- $M_L$ Molar mass of liquid [$kg \ kmol^{-1}$]
- $M_V$ Molar mass of gas or vapour [$kg \ kmol^{-1}$]
- $\rho_L$, $\rho_V$ liquid and gas density [$kg \ m^{-3}$]
- $\mu_L$, $\mu_V$ liquid and gas viscosity [$Pa \ s$]
- $\sigma_L$ liquid surface tension [$kg \ s^{-2}$] 
- $D_L$, $D_V$ liquid and gas diffusivities [$m^2 \ s^{-1}$]