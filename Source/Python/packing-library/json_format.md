# Packing library format

How the DLL reads the packing library and its Level 2 models, and how to check the DLL against Python. All units SI unless the field name says otherwise.

## Files
| File | What |
|---|---|
| `Packings/library.json` | the library index: library info, units, families, and one entry per packing with its folder |
| `Packings/<family folder>/<ID>/<ID>.json` | one packing: identity, geometry, Billet–Schultes constants, and its Level 2 models if trained |
| `Packings/<family folder>/<ID>/<ID>_<output>.onnx` | a Level 2 model for one output (`dp`, `holdup`, `kLa`, `kGa`), next to its packing file |
| `examples/RSR_0_7_M_tests.json` | 32 operating points for Raschig Super-Ring #0.7 with every property given and the Python results, Level 1 and Level 2; the DLL must match to 1e-6 relative |
| `examples/format_check.json` | two ONNX models (`format_check_linear.onnx`, `format_check_network.onnx`) with 6 cases, two outside the valid range, to test ONNX loading and the range flag alone; match to 1e-9 relative |
| `make_packing_files.py` | writes `Packings/` from `billet_packings.csv` and trains the Level 2 models for the packings listed in `training_data/training_data.csv` |
| `train.py` | trains one packing on measured data (`user_data_format.md`); used by `make_packing_files.py` |

## library.json
| Field | Meaning |
|---|---|
| `library` | `id`, `name`, `version`, `schemaVersion`, `description`, `author` |
| `units` | units of the quantities in the packing files |
| `families` | `id` and display `name` of each packing family |
| `packings` | one entry per packing: `id`, `family`, display `name`, `path` (folder relative to `Packings/`) |

## Packing file
| Field | Meaning |
|---|---|
| `id` | library id, e.g. `RSR_0_7_M`: family code, size, material code (M metal, P plastic, C ceramic), and suffixes for variants (`_ARR` arranged rings, `_2` a second sample of the same packing) |
| `identity` | `name`, `manufacturer` (or null), `family`, `material`, `arrangement` (`dumped` random, `regular` arranged or structured), `nominalSize` (mm or Super-Ring number; null for structured packings, whose size is a product code) |
| `physicalProperties` | `packingDensity` (1/m³, null for most structured packings), `specificSurfaceArea` a (m²/m³), `voidFraction` ε, each `{value, unit}` |
| `billetSchultes` | `available`, `constants` `{CS, CFI, Ch, CP0, CL, CV}` (null where no source gives a value), `source` (where the constants come from, and any refit on training data) |
| `predictiveModel` | `available` (true when at least one model was trained), `models` `{output: path}` with paths relative to `Packings/` |

`CFI` is the flood-point constant C_Fl. A packing is usable for hydraulics when `CS`, `CFI`, `Ch` and `CP0` are all present.

Where the database has several rows for one packing, `make_packing_files.py` merges them: the hydraulic set (CS, CFI, Ch, CP0) comes whole from one row and CL, CV from one row; published sources first (Billet and Schultes 1999, Billet 1995, Rejl et al. 2015), then our fits; a row whose note says "data check pending" is used only when there is no other; a mass-transfer pair is combined with a hydraulic set only from a row with the same a and ε. A packing with published constants keeps them when it is trained, and its Level 2 models correct them; a packing with only our fits has its constants refit on its training data first.

## Level 2 models (.onnx)
Every model has the same interface, whatever its form (linear or network):

| | Name | Type | Meaning |
|---|---|---|---|
| input | `X` | double [N, 2] | columns `Re_L`, `x_flood` |
| output | `log_correction` | double [N, 1] | y |
| output | `correction_factor` | double [N, 1] | exp(y) |
| output | `in_valid_range` | bool [N, 1] | false when `Re_L` or `x_flood` is outside the range the model was trained on (inclusive) |

Inputs: `Re_L` = u_L ρ_L / (a μ_L) with u_L in m/s; `x_flood` = u_G / u_G,flood, both from Level 1. The model metadata (`metadata_props`) holds `output`, `form`, `valid_range`, `level1_constants` (the constants the model was trained on top of) and `trained_on_runs`. Opset 17, IR version 8 (ONNX Runtime 1.10 or later; in C#, Microsoft.ML.OnnxRuntime).

Evaluation at one operating point:
1. Compute Level 1 and the two inputs.
2. Run the model for that output.
3. If `in_valid_range` is true: corrected output = Level 1 output × `correction_factor`. If false: return Level 1 for that output, with a flag.
4. If the packing's constants differ from the model's `level1_constants` (for example, a user changed them), do not apply the model.

## Level 1 (what the DLL computes before Level 2)
Hydraulics (loading point, flood point, ΔP, hold-up): Billet (1995) as in `billet()`, `loading_uG()` and `flood_uG()` in `packlib.py`. The flood-point hold-up uses a reference water of 998.21 kg/m³ and 1.0014e-3 Pa·s. ΔP and hold-up have no answer past the flood point.

Mass transfer, Billet (1995), below the loading point only (no answer above it); u_L in m/s:
- d_h = 4ε/a (eq 5-15)
- film hold-up h_L = (12 μ_L a² u_L / (g ρ_L))^(1/3) (eq 4-27), g = 9.81
- a_Ph = a · 3 ε^0.5 Re_L^−0.2 We_L^0.75 Fr_L^−0.45, with Re_L = u_L ρ_L/(a μ_L), We_L = u_L² ρ_L/(σ_L a), Fr_L = u_L² a / g (eq 5-16; the Froude exponent is −0.45)
- β_L = C_L · 12^(1/6) (u_L/h_L)^0.5 (D_L/d_h)^0.5 (eq 5-4 ÷ a_Ph)
- β_V = C_V · a^0.5 / (d_h^0.5 (ε − h_L)^0.5) · D_V · Re_V^0.75 · Sc_V^(1/3), with Re_V = u_G ρ_G/(a μ_G), Sc_V = μ_G/(ρ_G D_V) (eq 5-13 ÷ a_Ph)
- outputs k_L·a = β_L·a_Ph and k_G·a = β_V·a_Ph (1/s). a_Ph is not an output.

C_L and C_V were fitted to measured k·a with this a_Ph inside the model, so they are valid only with these equations.

## Test file
`examples/RSR_0_7_M_tests.json` uses the library packing `RSR_0_7_M` and its four models. Each point has `inputs` (u_L in m³/(m² h), u_G in m/s, T, column diameter, and every property: `rho_L`, `mu_L`, `sigma_L`, `rho_G`, `mu_G`, `D_L`, `D_V`) and `expected`: the loading and flood velocities, Level 1 ΔP, hold-up, k_L·a and k_G·a, the Level 2 inputs, and for each output the model's `log_correction`, `correction_factor`, `in_valid_range` and the corrected value. Properties are given so the DLL can be checked before it takes them from its property package.

## Limits to know
- A model applies only inside the range of its training data. Wang's k_G·a runs cover one or two liquid loads, so a k_G·a model applies only near those loads.
- C_L fitted on water does not carry over to viscous liquids: on Song's (2017) aqueous glycerol data it overpredicts k_L·a by a factor of 3 to 5. A plant with a viscous liquid needs its own data.
