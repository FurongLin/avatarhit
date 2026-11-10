Focused correction precision checks

Result: 65 assertions passed, 0 failed (see results.txt).

Run from the Unity project root:
  python tmp/large-region-precision-check/extract_methods.py
  dotnet run --project tmp/large-region-precision-check/PrecisionCheck.csproj --verbosity quiet

extract_methods.py reads the CURRENT production C# source and copies these actual
methods, unchanged, into ExtractedMethods.cs:
  SceneVisionCorrections.cs:
    TryResolveCorrectionToy, ToyKindConflicts, CorrectionToySchema,
    BoxNumberIsSourceLocation, TryExplicitCorrectionDestination
  SceneVisionModel.cs:
    TryReadPoint, PointSchema, NumberArray

It also extracts the caller's exact found/coordinate guard expression from
FindCorrectedTarget. A minimal wrapper mirrors only the surrounding try/catch
to exercise malformed responses. extraction_manifest.txt records hashes of the
extracted production methods. Re-run extraction after production source changes.

The console project targets the installed .NET 9 SDK and references the project's
existing Newtonsoft.Json DLL. It introduces no package dependency or Unity test
assembly and does not run Unity or contact an LLM.

What is verified:
  - Ollama [x,y] and Gemini [y,x] primary/support coordinate conventions.
  - Primary point on Robot plus two distinct support points on Bear selects Bear.
  - The returned confirmed pixel reaches the final selected Bear.
  - Explicit kind=bear blocks Robot even if the full label mentions a robot.
  - A genuine robot request remains selectable.
  - Duplicate pixels, split-target votes, rejected sources, rejected candidates,
    explicit source negation, and outside-region candidates cannot pass consensus.
  - Missing kind/label, found=false, malformed found/support, invalid coordinates,
    and a null response fail safely.
  - The schema requires kind, label, support points and backend-specific primary
    coordinates.
  - Source-location box phrases differ from explicit destination/plain phrases.
  - A source-reference box followed by an explicit destination box produces the
    destination substring, so a first box-number lookup uses the destination.
  - The last explicit destination overrides earlier explicit destinations.
  - next-to/close-to/adjacent-to reference phrases are not explicit destinations;
    close-to/adjacent-to also remain source-only in the fallback classification.

What is mocked / not verified:
  - Physics raycasts are deterministic pixel-to-object lookups.
  - Floor-region membership is a deterministic per-object test flag.
  - NamesToy uses a small bear/teddy/robot alias table; production scene naming
    and category enumeration are not exercised.
  - No real GPU capture, LLM grounding, model/API schema acceptance, Unity collider
    geometry, VR interaction, robot movement, timing, or complete correction
    coroutine is verified.
  - Phrase tests exercise BoxNumberIsSourceLocation and the actual explicit
    destination substring helper. The final NumberedBox scene-object lookup and
    the complete HandleCorrection routing are not executed.

All harness files live under tmp/large-region-precision-check. Production source
was not modified by this verification task.
