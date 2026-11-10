partial class Harness
{
    const float MultimodalRetrySeconds = 2f;
    const float MultimodalSlowRetrySeconds = 10f, MultimodalWarningSeconds = 30f;
    const int MultimodalFastTries = 10;

    void UpdateMultimodal(float now)
    {
        OVRManager manager = OVRManager.instance;
        if (!handsWithControllers)
        {
            if (multimodalOn || (manager != null && manager.launchSimultaneousHandsControllersOnStartup))
                OVRInput.DisableSimultaneousHandsAndControllers();
            if (manager != null)
                manager.launchSimultaneousHandsControllersOnStartup = false;
            ResetMultimodalRequest();
            return;
        }
        ConfigureMixedInputStartup();
        if (manager == null || !(XRSettings.enabled && XRSettings.isDeviceActive))
        {
            ResetMultimodalRequest();
            return;
        }
        ulong session = manager.xrSession;
        if (session != multimodalSession)
        {
            ResetMultimodalRequest();
            multimodalSession = session;
        }
        if (multimodalOn || now < nextMultimodalTry)
            return;
        multimodalTries++;
        nextMultimodalTry = now + (multimodalTries < MultimodalFastTries ? MultimodalRetrySeconds : MultimodalSlowRetrySeconds);
        multimodalOn = OVRInput.EnableSimultaneousHandsAndControllers();
        if (multimodalOn)
            ReportTrackingStatus("Mixed input enable request accepted; session=" + session + "; attempt=" + multimodalTries, false);
        else if (multimodalTries >= MultimodalFastTries && now >= nextMultimodalWarning)
        {
            nextMultimodalWarning = now + MultimodalWarningSeconds;
            ReportTrackingStatus("Mixed input enable request not accepted yet; retrying every " +
                MultimodalSlowRetrySeconds + " seconds; session=" + session + "; attempt=" + multimodalTries, true);
        }
    }

    void ResetMultimodalRequest()
    {
        multimodalOn = false;
        multimodalTries = 0;
        nextMultimodalTry = nextMultimodalWarning = 0f;
        multimodalSession = 0;
    }

    void ConfigureMixedInputStartup()
    {
        OVRManager manager = OVRManager.instance;
        if (handsWithControllers && manager != null)
            manager.launchSimultaneousHandsControllersOnStartup = true;
    }

    void RecoverMixedInput()
    {
        ResetMultimodalRequest();
        nextHandSearch = 0f;
    }

    void OnApplicationFocus(bool focused)
    {
        if (focused)
            RecoverMixedInput();
    }

    void OnApplicationPause(bool paused)
    {
        if (!paused)
            RecoverMixedInput();
    }
}
