Teddy (4) confirmation and broad-region execution regression checks

Result: 56 passed, 0 failed. See results.txt.

Run from the Unity project root:
  python tmp/teddy4-20261109/extract_regression_methods.py
  dotnet run --project tmp/teddy4-20261109/Teddy4Regression.csproj --verbosity quiet

The extractor copies six ACTUAL production methods without rewriting them:
  SceneVision.cs:
    SourcePointInsideRegion, SourceSelectionInsideRegion, IsUnscopedConfirmation,
    TryPrepareRegionExecution, HasTransferAction
  SceneVisionShowing.cs:
    TryRegionExecutionFallback

The actual YesReply, NoReply, ContinueReply and TerminalPunctuation declarations
are copied as well. regression_manifest.txt records method and regex hashes.

What is checked:
  - Confirmed physical Teddy (4) inside the circle is accepted when its unused
    model coordinates are zero, NaN or outside the image; it does not raycast
    those unused coordinates. An outside physical source is rejected.
  - Bare Yes/No/Continue without a pending clarification is blocked; pending
    replies and descriptive commands are allowed by the actual guard.
  - Broad-region execution prefers a requested category, then the nearest
    eligible footprint, and still chooses an eligible object if the description
    is unclear. It does not invent an object outside the scene or circle.
  - Excluded/rejected/held/inactive/kinematic/no-body/outside/no-bounds/drone
    candidates are not selected.
  - A model miss prepares a physical source, records uncertain execution and
    NaN image coordinates, and keeps the original pinned box 4 over model box 2.
  - A semantic model veto cannot stop a known transfer with a real in-region
    candidate and known destination. Noise, questions, negations and missing
    destinations do not fabricate transfer tasks.

Scope: real methods run in a standalone .NET 9 console. Scene objects, category
names, physical hits and floor-region geometry are deterministic test objects.
This is NOT Unity, live physics, headset, controller, microphone, VLM or XR/Link
runtime validation. It does not execute the full candidate coroutine or robot.

Also re-extracted and reran tmp/large-region-precision-check/: 65 passed,
0 failed after the new explicit rejection-reason logging.
