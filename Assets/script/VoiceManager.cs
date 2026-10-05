using System.Collections;
using UnityEngine;
using Oculus.Voice.Dictation;

public class VoiceManager : MonoBehaviour
{
    public AppDictationExperience dictation;
    public SceneVision sceneVision;

    [SerializeField] private float restartDelay = 1.0f;
    private bool restarting = false;

    private void Awake()
    {
        if (dictation == null)
        {
            dictation = GetComponent<AppDictationExperience>();
        }
    }

    private void OnEnable()
    {
        // 游戏运行中且发生脚本热重载/启用时执行
        if (Application.isPlaying)
        {
            SetupVoice();
        }
    }

    private void OnDisable()
    {
        UnregisterEvents();
        StopAllCoroutines();
        restarting = false;
    }

    private void SetupVoice()
    {
        if (dictation == null)
        {
            Debug.LogError("[VoiceManager] Dictation is not assigned!");
            return;
        }

        // 1. 重新注册事件
        UnregisterEvents();
        RegisterEvents();

        // 2. 彻底复位并重新开始监听
        StopAllCoroutines();
        restarting = false;
        StartCoroutine(ResetAndStartListeningRoutine());
    }

    private void RegisterEvents()
    {
        if (dictation?.DictationEvents == null) return;
        dictation.DictationEvents.OnFullTranscription.AddListener(OnFullTranscription);
        dictation.DictationEvents.OnError.AddListener(OnDictationError);
    }

    private void UnregisterEvents()
    {
        if (dictation?.DictationEvents == null) return;
        dictation.DictationEvents.OnFullTranscription.RemoveListener(OnFullTranscription);
        dictation.DictationEvents.OnError.RemoveListener(OnDictationError);
    }

    private IEnumerator ResetAndStartListeningRoutine()
    {
        // 关键点：热重载返回后，如果底层还卡在激活或麦克风占用状态，先强制拉停
        if (dictation.Active || dictation.MicActive)
        {
            dictation.Deactivate();
            // 等待半秒让原生音频设备彻底释放
            yield return new WaitForSeconds(0.5f);
        }

        // 等待设定的恢复延迟
        yield return new WaitForSeconds(restartDelay);

        StartListening();
    }

    private void StartListening()
    {
        if (dictation == null) return;

        // 如果底层已经清理干净，安全拉起
        if (!dictation.Active)
        {
            Debug.Log("[VoiceManager] Listening...");
            dictation.Activate();
        }
        else
        {
            // 如果依然卡在 Active，再强制复位一次
            Restart();
        }
    }

    private void OnFullTranscription(string text)
    {
        Debug.Log("[VoiceManager] User said: " + text);

        if (!string.IsNullOrWhiteSpace(text) && sceneVision != null)
        {
            sceneVision.FindObject(text);
        }

        Restart();
    }

    private void OnDictationError(string error, string message)
    {
        Debug.LogWarning($"[VoiceManager] Dictation error: {error} - {message}");
        Restart();
    }

    public void Restart()
    {
        if (!restarting && gameObject.activeInHierarchy)
        {
            StartCoroutine(RestartListening());
        }
    }

    private IEnumerator RestartListening()
    {
        restarting = true;

        if (dictation != null && dictation.Active)
        {
            dictation.Deactivate();
        }

        yield return new WaitForSeconds(restartDelay);

        StartListening();
        restarting = false;
    }

    // 提供 Inspector 右键一键手动复位（如果意外被系统打断时使用）
    [ContextMenu("Force Reset Voice")]
    public void ForceReset()
    {
        SetupVoice();
    }
}