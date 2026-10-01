using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class LLMCommandParser : MonoBehaviour
{
    private const string OllamaUrl = "http://localhost:11434/api/generate";
    private const string ModelName = "qwen3.5:4b";
    public ObjectRegistry objectRegistry;
    public AvatarMove avatarMove;
    
    // 发给 Ollama 的数据
    [System.Serializable]
    public class OllamaRequest
    {
        public string model;
        public string prompt;
        public bool stream;
        public bool think;
        public string format;
    }

    // Ollama 返回的数据
    [System.Serializable]
    public class OllamaResponse
    {
        public string response;
    }

    // 最终我们真正需要的机器人命令
    [System.Serializable]
    public class RobotCommand
    {
        public string action;
        public string objectName;
        public string targetName;
    }

    public void ParseCommand(string userText)
    {
        StartCoroutine(SendToOllama(userText));
    }

    private IEnumerator SendToOllama(string userText)
    {
        string prompt =
            "You are a command parser for a VR robot.\n" +
            "Return JSON with exactly these fields: action, objectName, targetName.\n" +
            "For take, bring, move or put commands, action must be move_object.\n" +
            "Convert spoken target numbers to this exact format:\n" +
            "target one -> Target1\n" +
            "target two -> Target2\n" +
            "target three -> Target3\n" +
            "Examples:\n" +
            "\"Take the coffee cup to target one\" -> " +
            "{\"action\":\"move_object\",\"objectName\":\"CoffeeCup\",\"targetName\":\"Target1\"}\n" +
            "\"Take the tennis bat to target two\" -> " +
            "{\"action\":\"move_object\",\"objectName\":\"TennisBat\",\"targetName\":\"Target2\"}\n" +
            "Do not explain anything.\n" +
            "User command: " + userText;

        OllamaRequest data = new OllamaRequest
        {
            model = ModelName,
            prompt = prompt,
            stream = false,
            think = false,
            format = "json"
        };

        string json = JsonUtility.ToJson(data);

        using UnityWebRequest request =
            new UnityWebRequest(OllamaUrl, "POST");

        byte[] body = Encoding.UTF8.GetBytes(json);

        request.uploadHandler = new UploadHandlerRaw(body);
        request.downloadHandler = new DownloadHandlerBuffer();

        request.SetRequestHeader(
            "Content-Type",
            "application/json"
        );

        yield return request.SendWebRequest();

        if (request.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError("Ollama Error: " + request.error);
            yield break;
        }

        // Ollama 整个 response
        OllamaResponse ollamaResponse =
            JsonUtility.FromJson<OllamaResponse>(
                request.downloadHandler.text
            );

        Debug.Log("LLM Raw JSON: " + ollamaResponse.response);

        // 把 LLM 返回的 JSON 再变成 RobotCommand
        RobotCommand command =
            JsonUtility.FromJson<RobotCommand>(
                ollamaResponse.response
            );

        Debug.Log("Action: " + command.action);
        Debug.Log("Object: " + command.objectName);
        Debug.Log("Target: " + command.targetName);

        Transform targetObject =
            objectRegistry.FindObject(command.objectName);

        Transform destination =
            objectRegistry.FindTarget(command.targetName);

        if (targetObject != null && destination != null)
        {
            Debug.Log(
                "Task found: " +
                targetObject.name +
                " -> " +
                destination.name
            );

            avatarMove.StartTask(
                targetObject,
                destination
            );
        }
    }
}