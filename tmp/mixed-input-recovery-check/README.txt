Focused mixed-input recovery checks

Run from Unity project root:
  python tmp/mixed-input-recovery-check/extract_methods.py
  dotnet run --project tmp/mixed-input-recovery-check/MixedInputCheck.csproj --verbosity quiet

The extraction script copies six ACTUAL production methods unchanged from
Assets/script/HandGestureInput.cs into ExtractedMethods.cs, plus the production
Multimodal timing constants. extraction_manifest.txt records source hashes.

Tests cover startup launch flag configuration, healthy accepted-request caching,
continued retries after ten failures, early/slow retry timing, thirty-second
warning rate limiting, XR session changes, inactive/disabled XR, late manager
availability, mount/focus recovery reset, resume callbacks, and explicit mode
off/on while the request remains owned.

OVRManager, XRSettings, OVRInput and ReportTrackingStatus are minimal deterministic
stubs. This validates application state transitions and native-call scheduling;
it does NOT validate Unity/OVR event delivery, Meta runtime capabilities, real
hand/controller tracking, Link, microphone audio, or push-to-talk hardware.
The boolean result represents accepted enable request, not proven tracking.

This temporary console project introduces no package dependency and does not
load Unity or contact an external model/server.
