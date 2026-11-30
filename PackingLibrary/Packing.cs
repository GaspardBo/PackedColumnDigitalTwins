#nullable enable
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;


namespace PackingLibrary
{
    /// <summary>
    /// One packing, as stored in its own JSON file (e.g. RSR_1_M/RSR_1_M.json).
    /// Property names are mapped explicitly so the C# naming style can differ from the JSON.
    /// </summary>

    public sealed class Packing
    {

        // Actual loaded ONNX models, indexed by predicted property.
        private readonly Dictionary<string, PredictiveModel> _predictiveModels =
            new Dictionary<string, PredictiveModel>(
                StringComparer.OrdinalIgnoreCase);


        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("identity")]
        public PackingIdentity Identity { get; set; } =
            new PackingIdentity();

        [JsonPropertyName("physicalProperties")]
        public PhysicalProperties PhysicalProperties { get; set; } = new PhysicalProperties();

        [JsonPropertyName("billetSchultes")]
        public BilletSchultesData BilletSchultes { get; set; } = new BilletSchultesData();

        // JSON configuration: contains availability and model file paths.
        [JsonPropertyName("predictiveModel")]
        public PredictiveModelInfo PredictiveModel { get; set; } =
            new PredictiveModelInfo();

        // Runtime models: these are never serialized to JSON.
        [JsonIgnore]
        private IReadOnlyDictionary<string, PredictiveModel> PredictiveModels =>
            _predictiveModels;

        [JsonIgnore]
        public string? SourceFile { get; internal set; }

        // Convenience accessors

        [JsonIgnore]
        public string Name => Identity.Name;

        [JsonIgnore]
        public string FamilyId => Identity.Family;

        [JsonIgnore]
        public string Material => Identity.Material;

        [JsonIgnore]
        public double SpecificSurfaceArea =>
            PhysicalProperties.SpecificSurfaceArea.Value;

        [JsonIgnore]
        public double VoidFraction =>
            PhysicalProperties.VoidFraction.Value;

        [JsonIgnore]
        public double PackingDensity =>
            PhysicalProperties.PackingDensity.Value;

        [JsonIgnore]
        public bool HasCompleteBilletSchultesData =>
            BilletSchultes.Available && BilletSchultes.Constants.IsComplete;

        public bool HasPredictiveModel(string property) =>
            _predictiveModels.ContainsKey(property);

        /// <summary>
        /// Loads this packing's predictive models.
        /// Called by PackingManager only.
        /// </summary>
        internal void LoadPredictiveModels(string libraryDirectory)
        {
            UnloadPredictiveModels();

            if (!PredictiveModel.Available)
                return;

            try
            {
                foreach (string property in PredictiveModel.Properties)
                {
                    if (!PredictiveModel.TryGetModelFile(
                        property, out string? relativePath))
                        continue;

                    if (string.IsNullOrWhiteSpace(relativePath))
                        continue;

                    string modelPath = Path.GetFullPath(
                        Path.Combine(libraryDirectory, relativePath));

                    if (!File.Exists(modelPath))
                        throw new FileNotFoundException(
                            $"Model for {property} not found.",
                            modelPath);

                    _predictiveModels.Add(
                        property,
                        new PredictiveModel(modelPath));
                }
            }
            catch
            {
                UnloadPredictiveModels();
                throw;
            }
        }

        /// <summary>
        /// Retrieves the loaded model for a particular predicted property.
        /// </summary>
        public bool TryGetPredictiveModel(
            string property,
            out PredictiveModel? model)
        {
            return _predictiveModels.TryGetValue(property, out model);
        }

        /// <summary>
        /// Disposes all predictive models belonging to this packing.
        /// </summary>
        internal void UnloadPredictiveModels()
        {
            foreach (var model in _predictiveModels.Values)
                model.Dispose();

            _predictiveModels.Clear();
        }

        public double Predict(
            string property,
            double input,
            double reL,
            double xFlood)
        {

            if (!PredictiveModels.TryGetValue(
                property, out PredictiveModel? model))
            {
                throw new InvalidOperationException(
                    $"No predictive model available for '{property}'.");
            }

            return model.Predict(input, reL, xFlood);
        }

        public override string ToString() => $"{Id} ({Name})";
    }


    public sealed class PackingIdentity
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>Null when the manufacturer is not known.</summary>
        [JsonPropertyName("manufacturer")]
        public string? Manufacturer { get; set; }

        /// <summary>Family id, matches an entry in the library's "families" list.</summary>
        [JsonPropertyName("family")]
        public string Family { get; set; } = string.Empty;

        [JsonPropertyName("material")]
        public string Material { get; set; } = string.Empty;

        /// <summary>"dumped" (random) or "regular" (arranged or structured).</summary>
        [JsonPropertyName("arrangement")]
        public string Arrangement { get; set; } = "dumped";

        [JsonIgnore]
        public bool IsStructured => string.Equals(Arrangement, "regular", StringComparison.OrdinalIgnoreCase);

        /// <summary>Nominal size in mm (a size number for Super-Rings); null when the packing has none (structured packings).</summary>
        [JsonPropertyName("nominalSize")]
        public double? NominalSize { get; set; }
    }

    public sealed class PhysicalProperties
    {
        [JsonPropertyName("packingDensity")]
        public QuantityValue PackingDensity { get; set; } = new QuantityValue();

        [JsonPropertyName("specificSurfaceArea")]
        public QuantityValue SpecificSurfaceArea { get; set; } = new QuantityValue();

        [JsonPropertyName("voidFraction")]
        public QuantityValue VoidFraction { get; set; } = new QuantityValue();
    }

    /// <summary>
    /// A number with its unit, e.g. { "value": 165, "unit": "m2/m3" }.
    /// "value" may be null when the source gives no value (e.g. no packing density for some fitted packings).
    /// </summary>
    public sealed class QuantityValue
    {
        /// <summary>The value as stored in the file; null when not known.</summary>
        [JsonPropertyName("value")]
        public double? RawValue { get; set; }

        /// <summary>The value, or <see cref="double.NaN"/> when it is not known (see <see cref="HasValue"/>).</summary>
        [JsonIgnore]
        public double Value
        {
            get => RawValue ?? double.NaN;
            set => RawValue = value;
        }

        [JsonIgnore]
        public bool HasValue => RawValue.HasValue;

        [JsonPropertyName("unit")]
        public string Unit { get; set; } = string.Empty;

        public override string ToString() => HasValue ? $"{Value} {Unit}" : $"(unknown) {Unit}";
    }

    public sealed class BilletSchultesData
    {
        [JsonPropertyName("available")]
        public bool Available { get; set; }

        [JsonPropertyName("constants")]
        public BilletSchultesConstants Constants { get; set; } = new BilletSchultesConstants();

        [JsonPropertyName("source")]
        public string? Source { get; set; }
    }

    /// <summary>
    /// Packing-specific constants of the Billet and Schultes (1999) model.
    /// A constant is null when the source table has no value for it.
    /// </summary>
    public sealed class BilletSchultesConstants
    {
        /// <summary>Loading point constant C_S.</summary>
        [JsonPropertyName("CS")] public double? CS { get; set; }

        /// <summary>Flooding point constant C_Fl.</summary>
        [JsonPropertyName("CFI")] public double? CFI { get; set; }

        /// <summary>Hydraulic area / holdup constant C_h.</summary>
        [JsonPropertyName("Ch")] public double? Ch { get; set; }

        /// <summary>Pressure drop constant C_P,0.</summary>
        [JsonPropertyName("CP0")] public double? CP0 { get; set; }

        /// <summary>Liquid-side mass transfer constant C_L.</summary>
        [JsonPropertyName("CL")] public double? CL { get; set; }

        /// <summary>Gas-side mass transfer constant C_V.</summary>
        [JsonPropertyName("CV")] public double? CV { get; set; }

        [JsonIgnore]
        public bool IsComplete =>
            CS.HasValue && CFI.HasValue && Ch.HasValue && CP0.HasValue && CL.HasValue && CV.HasValue;

        /// <summary>Names of the constants that have no value.</summary>
        public IEnumerable<string> GetMissingConstants()
        {
            if (CS is null) yield return nameof(CS);
            if (CFI is null) yield return nameof(CFI);
            if (Ch is null) yield return nameof(Ch);
            if (CP0 is null) yield return nameof(CP0);
            if (CL is null) yield return nameof(CL);
            if (CV is null) yield return nameof(CV);
        }
    }

    /// <summary>
    /// Predictive (ONNX) models for a packing, one file per predicted property, e.g.
    /// <code>
    /// "predictiveModel": {
    ///     "available": true,
    ///     "models": {
    ///         "HETP": "models/hetp_model.onnx",
    ///         "pressureDrop": "models/dp_model.onnx"
    ///     }
    /// }
    /// </code>
    /// A single <see cref="Available"/> flag says whether any of them may be used.
    /// </summary>
    public sealed class PredictiveModelInfo
    {
        /// <summary>Key under which a legacy <c>"file"</c> entry is stored in <see cref="Models"/>.</summary>
        public const string LegacyModelKey = "default";

        private Dictionary<string, string> _models = NewModelDictionary();

        /// <summary>True when the packing's predictive models may be used.</summary>
        [JsonPropertyName("available")]
        public bool Available { get; set; }

        /// <summary>
        /// Model file per predicted property (keys are case-insensitive). Paths are relative to the
        /// library directory (e.g. "models/hetp_model.onnx").
        /// </summary>
        [JsonPropertyName("models")]
        public Dictionary<string, string> Models
        {
            get => _models;
            set
            {
                _models = value is null ? NewModelDictionary() : new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase);
            }
        }


        /// <summary>Properties that have a model file listed (regardless of <see cref="Available"/>).</summary>
        [JsonIgnore]
        public IEnumerable<string> Properties =>
            _models.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key);

        /// <summary>True when models are available and one is listed for <paramref name="property"/>.</summary>
        public bool HasModel(string property) => TryGetModelFile(property, out _);

        /// <summary>
        /// Gets the (library-relative) model file for <paramref name="property"/>.
        /// Returns false when models are not available or none is listed for that property.
        /// </summary>
        public bool TryGetModelFile(string property, out string? file)
        {
            if (Available && property != null &&
                _models.TryGetValue(property, out var found) && !string.IsNullOrWhiteSpace(found))
            {
                file = found;
                return true;
            }

            file = null;
            return false;
        }

        private static Dictionary<string, string> NewModelDictionary() =>
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }


    public sealed class PredictiveModel : IDisposable
    {
        private readonly InferenceSession session;

        public PredictiveModel(string modelPath)
        {
            session = new InferenceSession(modelPath);
        }

        public double Predict(
            double input,
            double reL,
            double xFlood)
        {
            // Construct input tensor.
            var inputTensor = new DenseTensor<double>(
                new[] { 1, 2 });

            inputTensor[0, 0] = reL;
            inputTensor[0, 1] = xFlood;

            var inputs = new[]
            {
            NamedOnnxValue.CreateFromTensor("X", inputTensor)
        };

            string[] outputNames =
            {
            "log_correction",
            "correction_factor",
            "in_valid_range"
        };

            using var results = session.Run(inputs, outputNames);

            double correctionFactor = results
                .First(x => x.Name == "correction_factor")
                .AsTensor<double>()[0, 0];

            bool inValidRange = results
                .First(x => x.Name == "in_valid_range")
                .AsTensor<bool>()[0, 0];

            // Outside the training range, use Level 1.
            if (!inValidRange)
                return input;

            return input * correctionFactor;
        }

        public void Dispose()
        {
            session.Dispose();
        }
    }
}