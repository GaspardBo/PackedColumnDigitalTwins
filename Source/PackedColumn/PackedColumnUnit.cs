using CAPEOPEN100;
using Microsoft.Win32;
using Mose.CapeOpenToolkit.UnitProxy;
using PackedColumn.PackedColumn;
using PackingLibrary;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using IStream = System.Runtime.InteropServices.ComTypes.IStream;

namespace PackedColumn
{
    // =====================================================================
    //  PackedColumnUnit.cs
    //  CAPE-OPEN packed column model built on the Mose toolkit.
    //  the PackedColumnUnit class is the CAPE-OPEN unit object which interfaces with the process simulator and the packed column model class.
    //  OnEdit shows a dialog for editing the column parameters, OnCalculate runs the model and writes the results to the output streams and result parameters, and ICapeUnitReport.ProduceReport returns a text report of the last calculation.
    //  
    //  Authors: Amogh Krishnanand Atreya & Gaspard Bouchard
    //  =====================================================================

    // CAPE-OPEN unit metadata, used for registration and in the simulator's unit selection dialog
    [ComVisible(true)]
    [ProgId("PackedColumn.PackedColumnUnit")]
    [Guid("052BE404-4FA4-40FD-AB55-1D7DF7D3234F")]
    [ClassInterface(ClassInterfaceType.None)]

    public class PackedColumnUnit : CapeOpenUnitSimple, ICapeUnitReport, IPersistStream, IPersistStreamInit
    {
        // import the Win32 API function to get the foreground window handle, used for setting the owner of the edit dialog
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

        // Resolves dependency DLLs (System.Memory, etc.) from this DLL's folder.
        static PackedColumnUnit()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveFromUnitFolder;
        }

        private static Assembly ResolveFromUnitFolder(object sender, ResolveEventArgs args)
        {
            var requested = new AssemblyName(args.Name);

            // skip resource satellite lookups
            if (requested.Name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
                return null;

            string dir = System.IO.Path.GetDirectoryName(typeof(PackedColumnUnit).Assembly.Location);
            string path = System.IO.Path.Combine(dir, requested.Name + ".dll");

            if (!System.IO.File.Exists(path))
                return null;

            // already loaded (any version)? reuse it
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                if (string.Equals(a.GetName().Name, requested.Name, StringComparison.OrdinalIgnoreCase))
                    return a;

            return Assembly.LoadFrom(path);
        }

        private readonly Guid _instanceId = Guid.NewGuid();

        // Logging settings
        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), "PackedColumn.log");
        private const bool VerboseLog = true;

        // Last calculation summary, shown in the Edit dialog
        private string _lastSummary = "No calculation has been run yet.";

        // Column model object, created in OnInitialize and used in OnCalculate
        private PackedColumnModel _model = null;

        // Packing library created in OnInitialize
        private PackingManager _packingManager = null;
        private string _defaultLibraryPath = ComputeDefaultLibraryPath();

        // relative to the DLL location
        private static string ComputeDefaultLibraryPath()
        {
            string dllDir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            return System.IO.Path.Combine(dllDir, "Packings", "library.json");
        }
        private string _loadedLibraryPath = null;

        // packing related fields
        private string _packingId = null;
        private string _packingFamily = null;
        private string _packingName = null;
        private Packing _selectedPacking = null;
        private bool _predictiveModelling = false;

        // -----------------------------------------------------------------
        //  Parameter table: name, description (with units), min, max, default
        // -----------------------------------------------------------------
        // TODO: Add unit column
        private sealed class ParamDef
        {
            public string Name, Description;
            public double Min, Max, Default;
        }

        // Parameter definition helper
        private static ParamDef D(string name, string desc, double min, double max, double def)
        {
            return new ParamDef { Name = name, Description = desc, Min = min, Max = max, Default = def };
        }

        private static readonly ParamDef[] InputParams =
        {
            // --- column ---
            D("ColHeight_m",         "Packed height, m", 0, 1e12, 1),
            D("ColDiameter_m",       "Column diameter, m", 0, 1e12, 1),
            D("Temperature_C",       "Isothermal column temperature, Celcius", 0, 1e12, 25),
            // --- mass transfer ---
            D("DiffusivityLiquid_m2s", "Solute diffusivity in liquid, m2/s", 1e-12, 1e-6, 1e-9),
            D("DiffusivityGas_m2s",    "Solute diffusivity in gas, m2/s",    1e-7,  1e-3, 1e-5),
        };

        // Results are written back to these parameters after each calculation
        private static readonly ParamDef[] ResultParams =
        {
            // --- calculation status (1 = yes, 0 = no) ---
            D("Result_IsFlooded",            "Result: column flooded (1 = yes, 0 = no)", 0, 1, 0),
            D("Result_PredictiveModelling",  "Result: predictive modelling used (1 = yes, 0 = no)", 0, 1, 0),

            // --- hydraulic performance ---
            D("Result_PressureDropPerHeight_Pa/m", "Result: pressure drop per packed height, Pa/m", 0, 1e12, 0),
            D("Result_PressureDrop_Pa",      "Result: total pressure drop, Pa", 0, 1e12, 0),
            D("Result_LiquidHoldup",         "Result: liquid holdup, m3/m3", 0, 1, 0),
            D("Result_Holdup_m3",            "Result: holdup volume, m3", 0, 1e12, 0),
            D("Result_LoadingVelocity_m/s",  "Result: gas loading velocity, m/s", 0, 1e12, 0),
            D("Result_FloodingVelocity_m/s", "Result: gas flooding velocity, m/s", 0, 1e12, 0),
            D("Result_PercentFlood",         "Result: percent of flood, %", 0, 1e12, 0),

            // --- superficial velocities ---
            D("Result_VG_m/s",               "Result: Gas superficial velocity, m/s", 0, 1e12, 0),
            D("Result_VL_m/s",               "Result: Liquid superficial velocity, m/s", 0, 1e12, 0),

            // --- mass flow rates ---
            D("Result_GasMassFlowOut_kg/s",    "Result: gas outlet mass flow, kg/s", 0, 1e12, 0),
            D("Result_LiquidMassFlowOut_kg/s", "Result: liquid outlet mass flow, kg/s", 0, 1e12, 0),

            // --- inlet compositions ---
            D("Result_YIn",                  "Result: solute mole fraction in the gas inlet", 0, 1, 0),
            D("Result_XIn",                  "Result: solute mole fraction in the liquid inlet", 0, 1, 0),

            // --- outlet compositions ---
            D("Result_YOut",                 "Result: solute mole fraction in the gas outlet", 0, 1, 0),
            D("Result_XOut",                 "Result: solute mole fraction in the liquid outlet", 0, 1, 0),

            // --- equilibrium compositions ---
            D("Result_YEq",                  "Result: gas equilibrium solute mole fraction", 0, 1, 0),
            D("Result_XEq",                  "Result: liquid equilibrium solute mole fraction", 0, 1, 0),

            // --- individual mass-transfer coefficients ---
            D("Result_kG_m/s",               "Result: Gas side mass transfer coefficient, m/s", 0, 1e12, 0),
            D("Result_kL_m/s",               "Result: Liquid side mass transfer coefficient, m/s", 0, 1e12, 0),

            // --- volumetric mass-transfer coefficients ---
            D("Result_kG_1/s",               "Result: Gas volumetric mass transfer coefficient, 1/s", 0, 1e12, 0),
            D("Result_kL_1/s",               "Result: Liquid volumetric mass transfer coefficient, 1/s", 0, 1e12, 0),

            // --- overall mass-transfer coefficients ---
            D("Result_OverallKG_m/s",        "Result: Overall gas mass transfer coefficient, m/s", 0, 1e12, 0),
            D("Result_OverallKL_m/s",        "Result: Overall liquid mass transfer coefficient, m/s", 0, 1e12, 0),

            // --- heights of transfer units ---
            D("Result_HTU_Gas_m",            "Result: overall gas height of a transfer unit, m", 0, 1e12, 0),
            D("Result_HTU_Liquid_m",         "Result: overall liquid height of a transfer unit, m", 0, 1e12, 0),

            // --- number of transfer units ---
            D("Result_NTU_Gas",              "Result: number of gas side transfer units", 0, 1e12, 0),
            D("Result_NTU_Liquid",           "Result: number of liquid side transfer units", 0, 1e12, 0),

            // --- separation parameters ---
            D("Result_StrippingFactor",      "Result: stripping factor", 0, 1e12, 0),

            // --- dimensionless hydraulic parameters ---
            D("Result_Re_Gas",               "Result: gas Reynolds number", 0, 1e12, 0),
            D("Result_Re_Liquid",            "Result: liquid Reynolds number", 0, 1e12, 0),
            D("Result_Fr_Liquid",            "Result: liquid Froude number", 0, 1e12, 0),
        };



        // =================================================================
        //  CAPE-OPEN lifecycle
        // =================================================================
        protected override void OnInitialize()
        {
            Log("OnInitialize called");
            Log("INSTANCE ID: " + _instanceId);
            try
            {
                if (_model == null)
                    _model = new PackedColumnModel();

                try { EnsurePackingLibrary(); } catch { }

                if (Ports.Count() == 0)
                {     // guard against a second stream declaration

                    // Add ports
                    Ports.Add(CapeOpenUnitPort.Create(CapeOpenPortType.Material, "GasIn", "Gas inlet (bottom)", CapeOpenPortDirection.Inlet));
                    Ports.Add(CapeOpenUnitPort.Create(CapeOpenPortType.Material, "LiquidIn", "Liquid inlet (top)", CapeOpenPortDirection.Inlet));
                    Ports.Add(CapeOpenUnitPort.Create(CapeOpenPortType.Material, "GasOut", "Gas outlet (top)", CapeOpenPortDirection.Outlet));
                    Ports.Add(CapeOpenUnitPort.Create(CapeOpenPortType.Material, "LiquidOut", "Liquid outlet (bottom)", CapeOpenPortDirection.Outlet));

                    // Add input parameters
                    foreach (ParamDef p in InputParams)
                        Parameters.Add(DoubleParameter.Create(p.Name, p.Description,
                            CapeOpenParameterMode.ReadWrite, p.Min, p.Max, p.Default));

                    // Add result parameters
                    foreach (ParamDef p in ResultParams)
                        Parameters.Add(DoubleParameter.Create(p.Name, p.Description,
                            CapeOpenParameterMode.Read, p.Min, p.Max, p.Default));

                    // Add packing library path
                    Parameters.Add(OptionParameter.Create(
                        "PackingLibraryPath",
                        "Path to the packing library JSON file",
                        CapeOpenParameterMode.ReadWrite,
                        null,      // possible option (null)
                        false,
                        _defaultLibraryPath)); //default value

                    // Add the solute name parameter
                    Parameters.Add(OptionParameter.Create("SoluteName",
                        "Transferring component (exact name in the PME component list)",
                        CapeOpenParameterMode.ReadWrite, null, false, "Carbon dioxide"));

                }

                // A PME may call Load before Initialize; apply any state that was waiting for the parameters to exist
                if (_pending != null)
                {
                    ApplyState(_pending);
                    _pending = null;
                    _savedSnapshot = SerializeState();
                }

                Log("OnInitialize finished (" + Ports.Count() + " ports)");
            }
            catch (Exception ex)
            {
                Log("Error in OnInitialize: " + ex);
                throw;
            }
        }

        // Helper class to wrap a Win32 window handle for use with ShowDialog in On Edit

        private sealed class WinHandle : IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public WinHandle(IntPtr h) { Handle = h; }
        }
        protected override void OnEdit()
        {
            Log("OnEdit called, apartment=" + Thread.CurrentThread.GetApartmentState());

            // ensure packing library is loaded
            EnsurePackingLibrary();

            // Gather everything on the calling thread
            var fields = InputParams.Select(p => new EditField
            {
                Name = p.Name,
                Description = p.Description,
                Min = p.Min,
                Max = p.Max,
                Value = P(p.Name)
            }).ToList();
            string report = BuildReport(ReportDetailed);

            string libraryPath = GetStringValueSettings("PackingLibraryPath");
            string soluteName = GetStringValueSettings("SoluteName");

            string[] availableSolutes = getComponents(new CapeOpenThermoMaterialObject[] {GetMaterialObject("GasIn"), GetMaterialObject("LiquidIn")});

            IntPtr owner = GetForegroundWindow();          // Aspen's active window
            if (owner == IntPtr.Zero)
                owner = Process.GetCurrentProcess().MainWindowHandle;

            bool accepted = false;
            bool predictive = _predictiveModelling;
            Packing chosen = null;
            Exception error = null;
            string newLibraryPath = null;
            string newSoluteName = null;
            PackingManager newManager = null;

            var t = new Thread(() =>
            {
                try
                {
                    using (var dlg = new ColumnEditForm(
                        "Packed Column",
                        fields,
                        report,
                        _packingManager,
                        _packingFamily,
                        _packingName,
                        _predictiveModelling,
                        libraryPath,
                        soluteName,
                        availableSolutes))
                    {
                        accepted = dlg.ShowDialog(new WinHandle(owner)) == DialogResult.OK;
                        if (accepted) { 
                            chosen = dlg.SelectedPacking; 
                            predictive = dlg.PredictiveModelling;
                            newLibraryPath = dlg.LibraryPath;
                            newSoluteName = dlg.SoluteName;
                            newManager = dlg.Manager;
                        }
                    }
                }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();

            if (error != null) { Log("Error in OnEdit: " + error); throw error; }

            // Write back on the calling thread
            if (accepted)
            {
                if (predictive != _predictiveModelling) Status = CapeOpenValidationStatus.NotYetValidated;
                _predictiveModelling = predictive;

                foreach (EditField f in fields)
                    if (P(f.Name) != f.Value)
                    {
                        SetDoubleValueSettings(f.Name, f.Value);
                        Log("Parameter " + f.Name + " set to " + f.Value);
                        Status = CapeOpenValidationStatus.NotYetValidated;  // force revalidation
                    }

                if (newLibraryPath != libraryPath)
                {
                    SetStringValueSettings("PackingLibraryPath", newLibraryPath);

                    _packingManager = newManager;
                    _loadedLibraryPath = System.IO.Path.GetFullPath(newLibraryPath);

                    Status = CapeOpenValidationStatus.NotYetValidated;
                }

                if (newSoluteName != soluteName)
                {
                    SetStringValueSettings("SoluteName", newSoluteName);
                    Log("Solute name set to " + newSoluteName);

                    Status = CapeOpenValidationStatus.NotYetValidated;
                }
            }

            if (accepted)
            {
                _selectedPacking = chosen;

                if (chosen != null)
                {
                    _packingId = chosen.Id;
                    _packingFamily = chosen.Identity.Family;
                    _packingName = chosen.Identity.Name;
                }
                else
                {
                    _packingId = null;
                    _packingFamily = null;
                    _packingName = null;
                }

                Status = CapeOpenValidationStatus.NotYetValidated;
            }

            UpdateModelSpecs();  // update the model with the new parameters
        }

        public override bool Validate(ref string message)
        {
            return base.Validate(ref message);
        }

        // =================================================================
        //  Calculation
        // =================================================================
        protected override void OnCalculate()
        {
            Log("OnCalculate called");
            try
            {
                _warnings.Clear();          // start every calculation with a clean list
                ResolveSelectedPacking();
                Check(_selectedPacking != null, "No packing selected. Open Edit and choose one.");
                EnsurePackingLibrary();
                UpdateModelSpecs();                                   // model was only updated in OnEdit before

                var gasIn = GetMaterialObject("GasIn");
                var liqIn = GetMaterialObject("LiquidIn");
                var gasOut = GetMaterialObject("GasOut", false);
                var liqOut = GetMaterialObject("LiquidOut", false);

                double V = gasIn.TotalFlow, L = liqIn.TotalFlow;      // mol/s
                double T = GetDoubleValueSettings("Temperature_C") + 273.15;
                double Tg = gasIn.Temperature, Tl = liqIn.Temperature;
                double Pg = gasIn.Pressure, Pl = liqIn.Pressure;
                double[] yv = gasIn.Fraction, xv = liqIn.Fraction;
                Check(V > 0 && L > 0, "Gas and liquid inlet flows must be > 0.");
                Check(yv != null && xv != null, "Inlet compositions are not available.");

                // re-establish the phase state of the copies before reading phase properties
                FlashAt(gasIn, T, Pg);
                FlashAt(liqIn, T, Pl);

                string solute = GetStringValueSettings("SoluteName");
                int i = Array.IndexOf(gasIn.Ids, solute);
                Check(i >= 0, "SoluteName '" + solute + "' not found. Components: " + string.Join(", ", gasIn.Ids));

                // equilibrium slope at mean temperature and gas inlet pressure (dilute, isothermal)
                double m = KSlope(gasIn, liqIn, i, T, Pg);

                double sigma = SurfaceTension(gasIn, liqIn, T, Pg);

                UpdateModelOCs(gasIn, liqIn);
                _model.SetMassTransfer(L, V, m, yv[i], xv[i], sigma,
                                       P("DiffusivityLiquid_m2s"), P("DiffusivityGas_m2s"));
                _model.Calculate();
                var res = _model.Results;

                Check(!res.IsFlooded, "Column is flooded (" + res.PercentFlood.ToString("F0") + "% of flood).", true);

                // solute balance: N mol/s moves from gas to liquid (negative when stripping)
                double N = V * (yv[i] - res.GasMoleFractionOutlet);

                double[] gFlow = yv.Select(y => y * V).ToArray();
                double[] lFlow = xv.Select(x => x * L).ToArray();
                gFlow[i] -= N;
                lFlow[i] += N;
                Check(gFlow[i] >= 0 && lFlow[i] >= 0, "Solute balance went negative, check m and the specification.", res.IsFlooded);

                double gTot = gFlow.Sum(), lTot = lFlow.Sum();
                if (!res.IsFlooded)
                {
                    WriteOutlet(gasOut, Pg - res.PressureDrop, T, gTot, gFlow.Select(f => f / gTot).ToArray());
                    WriteOutlet(liqOut, Pl, T, lTot, lFlow.Select(f => f / lTot).ToArray());
                }

                PublishResults(res);

                _lastSummary = BuildReport(ReportSummary);
                Log("OnCalculate finished");
            }
            catch (Exception ex)
            {
                _lastSummary = "Calculation failed: " + ex.Message;
                Log("Error in OnCalculate: " + ex);
                throw;
            }
        }

        // =================================================================
        // Column model handling
        // =================================================================

        public void UpdateModelSpecs()
        {
            if (_model == null)
                return;

            ResolveSelectedPacking();

            if (_selectedPacking == null)
                return;

            EnsurePackingLibrary();

            _packingManager.ActivatePacking(_selectedPacking.Id);

            _model.SetColumnSpecs(
                columnDiameter: P("ColDiameter_m"),
                packingHeight: P("ColHeight_m"));

            _model.SetPacking(_selectedPacking);
            _model.PredictiveModelling = _predictiveModelling;
        }

        public void UpdateModelOCs(CapeOpenThermoMaterialObject gasIn, CapeOpenThermoMaterialObject liqIn)
        {
            if (_model == null) return;

            ICapeThermoMaterialObject g = gasIn.ConnectedObject;
            ICapeThermoMaterialObject l = liqIn.ConnectedObject;
            Check(g != null, "Gas inlet material object is not available.");
            Check(l != null, "Liquid inlet material object is not available.");

            _model.SetOperatingConditions(
                rhoL: PhaseProp(l, "density", "Liquid", "mass"),
                etaL: PhaseProp(l, "viscosity", "Liquid", null),
                liquidMassFlow: PhaseMassFlow(l, "Liquid"),
                rhoV: PhaseProp(g, "density", "Vapor", "mass"),
                etaV: PhaseProp(g, "viscosity", "Vapor", null),
                gasMassFlow: PhaseMassFlow(g, "Vapor"));
        }

        // =================================================================
        //  CAPE-OPEN reporting
        // =================================================================

        // Define the report types
        // TODO: add more report types if needed, such as a detailed report with the column profile, etc.
        private const string ReportSummary = "Summary";
        private const string ReportDetailed = "Detailed";
        private string _selectedReport = ReportSummary;

        // ICapeUnitReport.reports : names of the available reports
        object ICapeUnitReport.reports
        {
            get { Log("get_reports"); return new string[] { ReportSummary, ReportDetailed }; }
        }

        // ICapeUnitReport.selectedReport
        string ICapeUnitReport.selectedReport
        {
            get { Log("get_selectedReport"); return _selectedReport; }
            set { Log("set_selectedReport " + value); _selectedReport = value; }
        }

        // ICapeUnitReport.ProduceReport
        void ICapeUnitReport.ProduceReport(ref string message)
        {
            Log("ProduceReport");
            message = BuildReport(_selectedReport);
        }

        private const int ReportWidth = 64;
        private const int LabelWidth = 36;
        private const int ValueWidth = 12;

        // Builds the "Summary" or "Detailed" report. Sections follow the order and grouping of ColumnResults.
        private string BuildReport(string which)
        {
            bool detailed = string.Equals(which, ReportDetailed, StringComparison.OrdinalIgnoreCase);
            var res = _model == null ? null : _model.Results;
            var sb = new StringBuilder();

            sb.AppendLine("PACKED COLUMN REPORT - " + (detailed ? "DETAILED" : "SUMMARY"));
            sb.AppendLine(new string('=', ReportWidth));

            if (res == null || !res.Calculated)
            {
                sb.AppendLine("No successful calculation yet.");
                AppendWarnings(sb);
                return sb.ToString();
            }

            if (res.IsFlooded)
                AppendFloodWarning(sb);

            AppendWarnings(sb);

            if (detailed)
            {
                Section(sb, "Calculation status");
                RowText(sb, "Column flooded", res.IsFlooded ? "YES" : "No");
                RowText(sb, "Predictive modelling", res.PredictiveModelling ? "Yes" : "No");
            }

            Section(sb, "Hydraulic performance");
            Row(sb, "Pressure drop per height", res.PressureDropPerHeight, "Pa/m");
            Row(sb, "Pressure drop", res.PressureDrop, "Pa");
            if (detailed)
            {
                Row(sb, "Liquid holdup", res.LiquidHoldup, "m3/m3");
                Row(sb, "Loading gas velocity", res.LoadingVelocity, "m/s");
                Row(sb, "Flooding gas velocity", res.FloodingVelocity, "m/s");
                Row(sb, "Percent of flood", res.PercentFlood, "%");

                Section(sb, "Superficial velocities");
                Row(sb, "Gas velocity", res.GasVelocity, "m/s");
                Row(sb, "Liquid velocity", res.LiquidVelocity, "m/s");
                Row(sb, "Gas superficial velocity", res.GasSuperficialVelocity, "m/s");
                Row(sb, "Liquid superficial velocity", res.LiquidSuperficialVelocity, "m/s");
            }

            Section(sb, "Mass flow rates");
            Row(sb, "Gas mass flow out", res.GasMassFlowOut, "kg/s");
            Row(sb, "Liquid mass flow out", res.LiquidMassFlowOut, "kg/s");

            Section(sb, "Inlet compositions (solute mole fraction)");
            Row(sb, "Gas inlet", res.GasMoleFractionInlet, "-");
            Row(sb, "Liquid inlet", res.LiquidMoleFractionInlet, "-");

            Section(sb, "Outlet compositions (solute mole fraction)");
            Row(sb, "Gas outlet", res.GasMoleFractionOutlet, "-");
            Row(sb, "Liquid outlet", res.LiquidMoleFractionOutlet, "-");

            if (detailed)
            {
                Section(sb, "Equilibrium compositions (solute mole fraction)");
                Row(sb, "Gas equilibrium", res.GasEquilibriumFraction, "-");
                Row(sb, "Liquid equilibrium", res.LiquidEquilibriumFraction, "-");

                Section(sb, "Individual mass-transfer coefficients");
                Row(sb, "Gas side, kG", res.GasMTC, "m/s");
                Row(sb, "Liquid side, kL", res.LiquidMTC, "m/s");

                Section(sb, "Volumetric mass-transfer coefficients");
                Row(sb, "Gas side, kGa", res.GasVolumetricMTC, "1/s");
                Row(sb, "Liquid side, kLa", res.LiquidVolumetricMTC, "1/s");

                Section(sb, "Overall mass-transfer coefficients");
                Row(sb, "Overall gas, KG", res.OverallGasMTC, "m/s");
                Row(sb, "Overall liquid, KL", res.OverallLiquidMTC, "m/s");

                Section(sb, "Heights of transfer units");
                Row(sb, "HTU overall gas", res.HTUGas, "m");
                Row(sb, "HTU overall liquid", res.HTULiquid, "m");
            }

            Section(sb, "Number of transfer units");
            Row(sb, "NTU gas", res.NTUGas, "-");
            Row(sb, "NTU liquid", res.NTULiquid, "-");

            if (detailed)
            {
                Section(sb, "Separation parameters");
                Row(sb, "Stripping factor", res.StrippingFactor, "-");

                Section(sb, "Dimensionless hydraulic parameters");
                Row(sb, "Gas Reynolds number", res.GasReynoldsNumber, "-");
                Row(sb, "Liquid Reynolds number", res.LiquidReynoldsNumber, "-");
                Row(sb, "Liquid Froude number", res.LiquidFroudeNumber, "-");

                Section(sb, "Predictive modelling");
                string[] props = res.PredictiveModelProperties;
                RowText(sb, "Predicted properties",
                        props != null && props.Length > 0 ? string.Join(", ", props) : "none");
            }

            return sb.ToString();
        }

        // ---- report formatting helpers ----

        private static void AppendFloodWarning(StringBuilder sb)
        {
            string stars = new string('*', ReportWidth);
            string blank = "*" + new string(' ', ReportWidth - 2) + "*";

            sb.AppendLine();
            sb.AppendLine(stars);
            sb.AppendLine(blank);
            sb.AppendLine(CenteredBanner("WARNING: COLUMN IS FLOODED"));
            sb.AppendLine(CenteredBanner("Treat the results below with caution."));
            sb.AppendLine(blank);
            sb.AppendLine(stars);
        }
        private void AppendWarnings(StringBuilder sb)
        {
            if (_warnings.Count == 0) return;

            Section(sb, "Warnings");
            foreach (string w in _warnings)
                sb.AppendLine("  ! " + w);
        }

        private static string CenteredBanner(string text)
        {
            int inner = ReportWidth - 2;
            int left = Math.Max(0, (inner - text.Length) / 2);
            string line = new string(' ', left) + text;
            return "*" + line.PadRight(inner) + "*";
        }

        private static void Section(StringBuilder sb, string title)
        {
            sb.AppendLine();
            sb.AppendLine(title);
            sb.AppendLine(new string('-', title.Length));
        }

        private static void Row(StringBuilder sb, string label, double value, string unit)
        {
            string text = double.IsNaN(value) || double.IsInfinity(value)
                ? "n/a"
                : value.ToString("G6", System.Globalization.CultureInfo.InvariantCulture);
            sb.AppendLine("  " + label.PadRight(LabelWidth) + text.PadLeft(ValueWidth) + "  " + unit);
        }

        private static void RowText(StringBuilder sb, string label, string text)
        {
            sb.AppendLine("  " + label.PadRight(LabelWidth) + text.PadLeft(ValueWidth));
        }


        // =================================================================
        //  Helper methods
        // =================================================================

        // Check packing library
        private void EnsurePackingLibrary()
        {
            string path = GetStringValueSettings("PackingLibraryPath");

            if (path == "" || path == null) return;

            // saved path may come from another machine; fall back to the library shipped with the DLL
            if (!System.IO.File.Exists(path) && System.IO.File.Exists(_defaultLibraryPath))
            {
                Log("Library not found at " + path + ", using " + _defaultLibraryPath);
                path = _defaultLibraryPath;
                SetStringValueSettings("PackingLibraryPath", path);
            }

            string fullPath = System.IO.Path.GetFullPath(path);

            if (_packingManager != null &&
                string.Equals(fullPath, _loadedLibraryPath,
                              StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                _packingManager = PackingManager.Load(fullPath);
                _loadedLibraryPath = fullPath;
                Log("Packing library loaded from " + path);
            }
            catch (Exception ex)
            {
                _packingManager = null;
                _loadedLibraryPath = null;
                Log("Failed to load packing library from " + path + ": " + ex.Message);
                throw new InvalidOperationException("Could not load packing library: " + path, ex);
            }
        }

        static double First(object o, string what)
        {
            double[] a = o as double[];
            if (a == null || a.Length == 0 || double.IsNaN(a[0]))
                throw new InvalidOperationException("Material returned no value for " + what + ".");
            return a[0];
        }

        private static CapeOpenFlashType FlashTP { get { return CapeOpenFlashType.TP; } }
        private static void FlashAt(CapeOpenThermoMaterialObject mat, double temperature, double pressure)
        {
            mat.Temperature = temperature;
            mat.Pressure = pressure;
            mat.CalculateEquilibrium(FlashTP);
        }
        private static void WriteOutlet(CapeOpenThermoMaterialObject o, double pressure,
                                        double temperature, double flow, double[] fractions)
        {
            o.Pressure = pressure;
            o.TotalFlow = flow;
            o.Fraction = fractions;
            o.Temperature = temperature;
            o.CalculateEquilibrium(FlashTP);
        }

        // warnings collected during the last calculation, shown in the reports
        private readonly List<string> _warnings = new List<string>();

        // warning = true : record the message in the reports' "Warnings" section and carry on
        // warning = false: throw, as before
        private void Check(bool ok, string message, bool warning = false)
        {
            if (ok) return;

            if (!warning)
                throw new InvalidOperationException(message);

            if (!_warnings.Contains(message))
            {
                _warnings.Add(message);
                Log("Warning: " + message);
            }
        }

        private CapeOpenThermoMaterialObject GetMaterialObject(string portName, bool duplicate = true)
        {
            var matPort = Ports.GetPortByName(portName) as MaterialPort;
            if (matPort == null)
                throw new InvalidOperationException("Port " + portName + " was not found.");

            var matObject = matPort.ConnectedObject as CapeOpenThermoMaterialObject;
            if (matObject == null)
                throw new InvalidOperationException("Port " + portName + " is not connected.");

            if (!duplicate) return matObject;

            var copy = matObject.DuplicateMaterialObject();
            if (copy == null || copy.ConnectedObject == null)
            {
                Log("Duplicate of port " + portName + " has no connected object");
                throw new InvalidOperationException("Could not duplicate the material object on port " + portName + ".");
            }
            return copy;
        }

        // Factor to convert the host's density (basis "mass") to kg/m3
        private static readonly double HostDensityScale = DetectDensityScale();

        private static double DetectDensityScale()
        {
            string host = Process.GetCurrentProcess().ProcessName;
            Log("Host process: " + host);   // check this once in the log to see what Aspen's process is called
            return host.StartsWith("apmain", StringComparison.OrdinalIgnoreCase) ? 1e-3 : 1.0;
        }

        double PhaseProp(ICapeThermoMaterialObject mat, string prop, string phase, string basis)
        {
            mat.CalcProp(new string[] { prop }, new string[] { phase }, "Mixture");
            double v = First(mat.GetProp(prop, phase, null, "Mixture", basis), prop + " (" + phase + ")");

            if (prop == "density" && basis == "mass")
            {
                v *= HostDensityScale;
                Check(v > 0.01 && v < 25000,
                      "Density (" + phase + ") = " + v + " kg/m3 is implausible; check the PME's units.");
            }
            return v;
        }

        static double PhaseMassFlow(ICapeThermoMaterialObject mat, string phase)
        {
            // total mass flow, kg/s, times the phase's mass fraction
            double total = First(mat.GetProp("totalFlow", "Overall", null, null, "mass"), "totalFlow");
            double frac = First(mat.GetProp("phaseFraction", phase, null, null, "mass"), "phaseFraction (" + phase + ")");
            return total * frac;
        }

        private string[] getComponents(CapeOpenThermoMaterialObject[] mats)
        {
            try
            {
                string[] componentNames = new string[0];
                foreach (CapeOpenThermoMaterialObject mat in mats)
                {
                    string[] names = mat.Ids;
                    componentNames = componentNames.Concat(names).Distinct().ToArray();
                }
                return componentNames;
            }
            catch (Exception ex)
            {
                Log("Could not read component list: " + ex.Message);
                return new string[0];
            }
        }

        //
        private static double KSlope(CapeOpenThermoMaterialObject gasIn, CapeOpenThermoMaterialObject liqIn,
                             int i, double T, double P)
        {
            return FugacityCoeff(liqIn, "Liquid", i, T, P) / FugacityCoeff(gasIn, "Vapor", i, T, P);
        }

        static double FugacityCoeff(CapeOpenThermoMaterialObject feed, string phase, int i, double T, double P)
        {
            var work = feed.DuplicateMaterialObject();
            double[] z = work.Fraction;
            if (z[i] < 1e-8)                                   // avoid zero-fraction failures
            {
                z[i] = 1e-8;
                double s = z.Sum();
                for (int k = 0; k < z.Length; k++) z[k] /= s;
                work.Fraction = z;
            }
            work.Temperature = T;
            work.Pressure = P;
            work.CalculateEquilibrium(CapeOpenFlashType.TP);

            var mat = work.ConnectedObject;
            mat.CalcProp(new string[] { "fugacityCoefficient" }, new string[] { phase }, "Mixture");
            double[] phi = (double[])mat.GetProp("fugacityCoefficient", phase, null, "Mixture", null);
            return phi[i];
        }

        // Surface tension (N/m) of the gas-liquid interface, from an equilibrium mixture of both feeds
        private static double SurfaceTension(CapeOpenThermoMaterialObject gasIn,
                                             CapeOpenThermoMaterialObject liqIn, double T, double press)
        {
            double V = gasIn.TotalFlow, L = liqIn.TotalFlow;
            double[] y = gasIn.Fraction, x = liqIn.Fraction;
            double[] n = y.Select((yk, k) => V * yk + L * x[k]).ToArray();
            double nTot = n.Sum();

            var work = liqIn.DuplicateMaterialObject();
            work.Temperature = T;
            work.Pressure = press;
            work.TotalFlow = nTot;
            work.Fraction = n.Select(v => v / nTot).ToArray();
            work.CalculateEquilibrium(CapeOpenFlashType.TP);   // both phases now exist

            var mat = work.ConnectedObject;
            mat.CalcProp(new[] { "surfaceTension" }, new[] { "VaporLiquid" }, "Mixture");
            return First(mat.GetProp("surfaceTension", "VaporLiquid", null, "Mixture", null), "surfaceTension");
        }

        // Helper method get double parameter values
        private double P(string name) { return GetDoubleValueSettings(name); }

        private double GetDoubleValueSettings(string settingName)
        {
            DoubleParameter setting = (DoubleParameter)(Parameters.GetParameterByName(settingName));
            return setting.Value;
        }

        private void SetDoubleValueSettings(string settingName, double value)
        {
            DoubleParameter setting = (DoubleParameter)(Parameters.GetParameterByName(settingName));
            setting.Value = value;
        }

        private string GetStringValueSettings(string name)
        {
            var setting = (OptionParameter)Parameters.GetParameterByName(name);
            return setting.Value;
        }

        private void SetStringValueSettings(string name, string value)
        {
            var setting = (OptionParameter)Parameters.GetParameterByName(name);
            setting.Value = value;
        }

        // Writes a result to its corresponding parameter and logs it. Exceptions are caught and logged, but not rethrown, to avoid breaking the unit.
        private void Publish(string name, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                Log("Skipped publishing " + name + " (not a finite number)");
                return;
            }

            try { SetDoubleValueSettings(name, value); }
            catch (Exception ex) { Log("Could not publish " + name + ": " + ex.Message); }
        }


        private void PublishResults(ColumnResults res)
        {
            // status
            Publish("Result_IsFlooded", res.IsFlooded ? 1 : 0);
            Publish("Result_PredictiveModelling", res.PredictiveModelling ? 1 : 0);

            // hydraulic performance
            Publish("Result_PressureDropPerHeight_Pa/m", res.PressureDropPerHeight);
            Publish("Result_PressureDrop_Pa", res.PressureDrop);
            Publish("Result_LiquidHoldup", res.LiquidHoldup);
            Publish("Result_Holdup_m3", res.LiquidHoldup * Math.PI / 4 * P("ColDiameter_m") * P("ColDiameter_m") * P("ColHeight_m"));
            Publish("Result_LoadingVelocity_m/s", res.LoadingVelocity);
            Publish("Result_FloodingVelocity_m/s", res.FloodingVelocity);
            Publish("Result_PercentFlood", res.PercentFlood);

            // superficial velocities
            Publish("Result_VG_m/s", res.GasSuperficialVelocity);
            Publish("Result_VL_m/s", res.LiquidSuperficialVelocity);

            // mass flow rates
            Publish("Result_GasMassFlowOut_kg/s", res.GasMassFlowOut);
            Publish("Result_LiquidMassFlowOut_kg/s", res.LiquidMassFlowOut);

            // compositions
            Publish("Result_YIn", res.GasMoleFractionInlet);
            Publish("Result_XIn", res.LiquidMoleFractionInlet);
            Publish("Result_YOut", res.GasMoleFractionOutlet);
            Publish("Result_XOut", res.LiquidMoleFractionOutlet);
            Publish("Result_YEq", res.GasEquilibriumFraction);
            Publish("Result_XEq", res.LiquidEquilibriumFraction);

            // mass-transfer coefficients
            Publish("Result_kG_m/s", res.GasMTC);
            Publish("Result_kL_m/s", res.LiquidMTC);
            Publish("Result_kG_1/s", res.GasVolumetricMTC);
            Publish("Result_kL_1/s", res.LiquidVolumetricMTC);
            Publish("Result_OverallKG_m/s", res.OverallGasMTC);
            Publish("Result_OverallKL_m/s", res.OverallLiquidMTC);

            // transfer units
            Publish("Result_HTU_Gas_m", res.HTUGas);
            Publish("Result_HTU_Liquid_m", res.HTULiquid);
            Publish("Result_NTU_Gas", res.NTUGas);
            Publish("Result_NTU_Liquid", res.NTULiquid);

            // separation and dimensionless parameters
            Publish("Result_StrippingFactor", res.StrippingFactor);
            Publish("Result_Re_Gas", res.GasReynoldsNumber);
            Publish("Result_Re_Liquid", res.LiquidReynoldsNumber);
            Publish("Result_Fr_Liquid", res.LiquidFroudeNumber);
        }

        private static void Log(string msg)
        {
            try
            {
                System.IO.Directory.CreateDirectory(@"C:\tmp");
                System.IO.File.AppendAllText(LogPath, DateTime.Now + " " + msg + Environment.NewLine);
            }
            catch { /* never let logging break the unit */ }
        }

        // =================================================================
        //  COM persistence (IPersistStream / IPersistStreamInit)
        // =================================================================
        private const int PersistVersion = 2;
        private static readonly string[] PersistedStringParams = { "PackingLibraryPath", "SoluteName" };

        private byte[] _savedSnapshot;       // serialized state at last Save/Load; used for IsDirty
        private PersistedState _pending;     // state loaded before OnInitialize created the parameters

        private sealed class PersistedState
        {
            public Dictionary<string, double> Doubles = new Dictionary<string, double>();
            public Dictionary<string, string> Strings = new Dictionary<string, string>();
            public string PackingId;
            public bool PredictiveModelling;
        }

        // ---- explicit interface implementations, all delegating to the helpers below ----
        void IPersistStream.GetClassID(out Guid id) { id = typeof(PackedColumnUnit).GUID; }
        void IPersistStreamInit.GetClassID(out Guid id) { id = typeof(PackedColumnUnit).GUID; }

        int IPersistStream.IsDirty() { return PersistIsDirty(); }
        int IPersistStreamInit.IsDirty() { return PersistIsDirty(); }

        void IPersistStream.Load(IStream s) { PersistLoad(s); }
        void IPersistStreamInit.Load(IStream s) { PersistLoad(s); }

        void IPersistStream.Save(IStream s, bool clear) { PersistSave(s, clear); }
        void IPersistStreamInit.Save(IStream s, bool clear) { PersistSave(s, clear); }

        void IPersistStream.GetSizeMax(out long size) { size = PersistSizeMax(); }
        void IPersistStreamInit.GetSizeMax(out long size) { size = PersistSizeMax(); }

        void IPersistStreamInit.InitNew()
        {
            Log("InitNew");
            _pending = null;
            _savedSnapshot = null;       // brand new object: dirty until first save
        }

        // ---- helpers ----
        private int PersistIsDirty()
        {
            // S_OK (0) = dirty, S_FALSE (1) = clean
            try
            {
                byte[] now = SerializeState();
                return (_savedSnapshot != null && now.SequenceEqual(_savedSnapshot)) ? 1 : 0;
            }
            catch { return 0; }
        }

        private long PersistSizeMax()
        {
            try { return SerializeState().Length + 4; }
            catch { return 1 << 20; }
        }

        private void PersistSave(IStream stm, bool clearDirty)
        {
            Log("PersistSave, clearDirty=" + clearDirty);
            byte[] payload = SerializeState();
            byte[] len = BitConverter.GetBytes(payload.Length);
            stm.Write(len, len.Length, IntPtr.Zero);
            stm.Write(payload, payload.Length, IntPtr.Zero);
            if (clearDirty) _savedSnapshot = payload;
        }

        private void PersistLoad(IStream stm)
        {
            Log("PersistLoad");
            int length = BitConverter.ToInt32(ReadExactly(stm, 4), 0);
            if (length < 0 || length > 64 * 1024 * 1024)
                throw new InvalidDataException("Corrupt PackedColumn state (length " + length + ").");

            PersistedState state = ReadState(ReadExactly(stm, length));

            if (Ports.Count() > 0)               // parameters already exist (Initialize came first)
            {
                ApplyState(state);
                _pending = null;
                _savedSnapshot = SerializeState();
            }
            else                                 // Load came before Initialize; OnInitialize will apply it
            {
                _pending = state;
            }
        }

        private byte[] SerializeState()
        {
            using (var ms = new MemoryStream())
            {
                using (var w = new BinaryWriter(ms, Encoding.UTF8))
                {
                    w.Write(PersistVersion);

                    // Doubles by name (inputs and results), so adding or removing parameters later stays compatible
                    var doubles = InputParams.Concat(ResultParams).ToList();
                    w.Write(doubles.Count);
                    foreach (ParamDef p in doubles)
                    {
                        w.Write(p.Name);
                        w.Write(P(p.Name));
                    }

                    w.Write(PersistedStringParams.Length);
                    foreach (string name in PersistedStringParams)
                    {
                        w.Write(name);
                        w.Write(GetStringValueSettings(name) ?? "");
                    }

                    w.Write(_packingId ?? "");
                    w.Write(_predictiveModelling);
                }
                return ms.ToArray();
            }
        }

        private static PersistedState ReadState(byte[] bytes)
        {
            var s = new PersistedState();
            using (var r = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8))
            {
                int version = r.ReadInt32();
                if (version > PersistVersion)
                    throw new InvalidDataException("State was saved by a newer version of PackedColumn (v" + version + ").");

                int nd = r.ReadInt32();
                for (int i = 0; i < nd; i++)
                {
                    string name = r.ReadString();
                    s.Doubles[name] = r.ReadDouble();
                }

                int ns = r.ReadInt32();
                for (int i = 0; i < ns; i++)
                {
                    string name = r.ReadString();
                    s.Strings[name] = r.ReadString();
                }

                string id = r.ReadString();
                s.PackingId = id.Length == 0 ? null : id;

                if (version >= 2) s.PredictiveModelling = r.ReadBoolean();
            }
            return s;
        }

        private void ApplyState(PersistedState s)
        {
            foreach (var kv in s.Strings)
                try { SetStringValueSettings(kv.Key, kv.Value); }
                catch (Exception ex) { Log("Could not restore " + kv.Key + ": " + ex.Message); }

            foreach (var kv in s.Doubles)
                try { SetDoubleValueSettings(kv.Key, kv.Value); }
                catch (Exception ex) { Log("Could not restore " + kv.Key + ": " + ex.Message); }

            _packingId = s.PackingId;
            _selectedPacking = null;
            ResolveSelectedPacking();

            _predictiveModelling = s.PredictiveModelling;

            Status = CapeOpenValidationStatus.NotYetValidated;
            Log("State restored (" + s.Doubles.Count + " doubles, packing id=" + _packingId + ")");
        }

        // Rebuilds _selectedPacking from the persisted family/name once the library is available
        private void ResolveSelectedPacking()
        {
            if (_selectedPacking != null || _packingId == null) return;
            try
            {
                EnsurePackingLibrary();
                _selectedPacking = _packingManager.GetPacking(_packingId); 

                if (_selectedPacking != null)
                {
                    // keep the family/name that ColumnEditForm expects in sync
                    _packingFamily = _selectedPacking.Identity.Family;
                    _packingName = _selectedPacking.Identity.Name;
                }
                else
                {
                    Log("Packing id '" + _packingId + "' not found in library");
                }
            }
            catch (Exception ex)
            {
                Log("Could not resolve packing id " + _packingId + ": " + ex.Message);
            }
        }

        // IStream.Read may return fewer bytes than requested, so loop until we have them all
        private static byte[] ReadExactly(IStream stm, int count)
        {
            var buf = new byte[count];
            IntPtr pRead = Marshal.AllocCoTaskMem(sizeof(int));
            try
            {
                int total = 0;
                while (total < count)
                {
                    var tmp = new byte[count - total];
                    Marshal.WriteInt32(pRead, 0);
                    stm.Read(tmp, tmp.Length, pRead);
                    int got = Marshal.ReadInt32(pRead);
                    if (got <= 0) throw new EndOfStreamException();
                    Buffer.BlockCopy(tmp, 0, buf, total, got);
                    total += got;
                }
            }
            finally { Marshal.FreeCoTaskMem(pRead); }
            return buf;
        }

        //COM registration and unregistration for Cape-Open
        [ComRegisterFunction]
        public static void RegisterFunction(Type t)
        {
            string clsid = t.GUID.ToString("B");

            // Register CAPE-OPEN component categories
            using (RegistryKey key =
                Registry.ClassesRoot.CreateSubKey(
                    @"CLSID\" + clsid + @"\Implemented Categories"))
            {
                key.CreateSubKey(
                    "{678C09A5-7D66-11D2-A67D-00105A42887F}")?.Close();

                key.CreateSubKey(
                    "{678C09A1-7D66-11D2-A67D-00105A42887F}")?.Close();
            }

            // Read MOSE assembly attributes
            Assembly assembly = t.Assembly;

            object[] attributes =
                assembly.GetCustomAttributes(
                    typeof(CapeOpenUnitInfoAttribute), false);

            // Register CAPE-OPEN metadata
            using (RegistryKey key =
                Registry.ClassesRoot.CreateSubKey(
                    @"CLSID\" + clsid + @"\CapeDescription"))
            {
                foreach (CapeOpenUnitInfoAttribute attr in attributes)
                {
                    switch (attr.CapeOpenUnitInfo)
                    {
                        case CapeOpenUnitInfoEnum.Name:
                            key.SetValue(
                                "Name",
                                attr.CapeOpenInfoValue);
                            break;

                        case CapeOpenUnitInfoEnum.Description:
                            key.SetValue(
                                "Description",
                                attr.CapeOpenInfoValue);
                            break;
                    }
                }
            }
        }

        [ComUnregisterFunction]
        public static void UnregisterFunction(Type t)
        {
            string clsid = t.GUID.ToString("B");

            string implementedCategories =
                @"CLSID\" + clsid + @"\Implemented Categories";

            // Remove CAPE-OPEN category registrations
            using (RegistryKey key =
                Registry.ClassesRoot.OpenSubKey(
                    implementedCategories, true))
            {
                if (key != null)
                {
                    key.DeleteSubKey(
                        "{678C09A5-7D66-11D2-A67D-00105A42887F}",
                        false);

                    key.DeleteSubKey(
                        "{678C09A1-7D66-11D2-A67D-00105A42887F}",
                        false);
                }
            }

            // Remove CAPE-OPEN metadata
            Registry.ClassesRoot.DeleteSubKeyTree(
                @"CLSID\" + clsid + @"\CapeDescription",
                false);
        }
    }
}
