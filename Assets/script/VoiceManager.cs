using UnityEngine;
using UnityEngine.InputSystem;
using Oculus.Voice.Dictation;

public class VoiceManager : MonoBehaviour
{
    public AppDictationExperience dictation;
    public LLMCommandParser llmParser;

    void Start()
    {
        dictation.DictationEvents.OnFullTranscription
            .AddListener(OnFullTranscription);
    }

    void Update()
    {
        if (Keyboard.current != null &&
            Keyboard.current.spaceKey.wasPressedThisFrame)
        {
            Debug.Log("Start listening...");
            dictation.Activate();
        }
    }

    void OnFullTranscription(string text)
    {
        Debug.Log("1. Wit result: " + text);

        if (llmParser == null)
        {
            Debug.LogError("2. llmParser is NULL!");
            return;
        }

        Debug.Log("2. llmParser exists");

        llmParser.ParseCommand(text);
    }
}