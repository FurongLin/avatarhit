using System.Collections;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

public class SceneVision : MonoBehaviour
{
    public Camera captureCamera;

    private const string OllamaUrl =
        "http://localhost:11434/api/generate";

    private const string ModelName =
        "qwen3.5:4b";


    [System.Serializable]
    public class VisionRequest
    {
        public string model;
        public string prompt;
        public string[] images;
        public bool stream;
        public bool think;
        public string format;
    }


    [System.Serializable]
    public class OllamaResponse
    {
        public string response;
    }


    [System.Serializable]
    public class ImagePoint
    {
        public float x;
        public float y;
    }


    public void FindObject(string userCommand)
    {
        Debug.Log(
            "SceneVision received command: " +
            userCommand
        );

        StartCoroutine(
            CaptureScene(userCommand)
        );
    }


    IEnumerator CaptureScene(string userCommand)
    {
        Debug.Log("Capturing scene...");

        yield return new WaitForEndOfFrame();

        int width = 640;
        int height = 480;

        RenderTexture rt =
            new RenderTexture(
                width,
                height,
                24
            );

        captureCamera.targetTexture = rt;

        Texture2D image =
            new Texture2D(
                width,
                height,
                TextureFormat.RGB24,
                false
            );

        captureCamera.Render();

        RenderTexture.active = rt;

        image.ReadPixels(
            new Rect(
                0,
                0,
                width,
                height
            ),
            0,
            0
        );

        image.Apply();

        captureCamera.targetTexture = null;
        RenderTexture.active = null;

        rt.Release();
        Destroy(rt);

        byte[] jpg =
            image.EncodeToJPG(80);

        Destroy(image);

        string base64 =
            System.Convert.ToBase64String(jpg);

        Debug.Log("Image captured.");

        StartCoroutine(
            SendToVLM(
                base64,
                userCommand
            )
        );
    }


    IEnumerator SendToVLM(
        string base64Image,
        string userCommand
    )
    {
        VisionRequest data =
            new VisionRequest
            {
                model = ModelName,

                prompt =
                    "You are controlling a robot in a virtual room. " +
                    "Identify the object referred to by the user's command. " +

                    "User command: \"" +
                    userCommand +
                    "\". " +

                    "Use normalized image coordinates from 0 to 1000. " +

                    "The top-left corner of the image is (0, 0). " +

                    "The bottom-right corner of the image is (1000, 1000). " +

                    "Return the CENTER POINT of the referred object. " +

                    "Both x and y MUST be between 0 and 1000. " +

                    "Return ONLY JSON with exactly these fields: " +

                    "{\"x\": 500, \"y\": 500}",

                images =
                    new string[]
                    {
                        base64Image
                    },

                stream = false,

                think = false,

                format = "json"
            };


        string json =
            JsonUtility.ToJson(data);


        using UnityWebRequest request =
            new UnityWebRequest(
                OllamaUrl,
                "POST"
            );

        byte[] body =
            Encoding.UTF8.GetBytes(json);

        request.uploadHandler =
            new UploadHandlerRaw(body);

        request.downloadHandler =
            new DownloadHandlerBuffer();

        request.SetRequestHeader(
            "Content-Type",
            "application/json"
        );


        Debug.Log(
            "Sending image to VLM..."
        );


        yield return
            request.SendWebRequest();


        if (request.result !=
            UnityWebRequest.Result.Success)
        {
            Debug.LogError(
                "VLM Error: " +
                request.error
            );

            yield break;
        }


        OllamaResponse response =
            JsonUtility.FromJson<OllamaResponse>(
                request.downloadHandler.text
            );


        Debug.Log(
            "===== RAW VLM RESPONSE =====\n" +
            response.response
        );


        ImagePoint point =
            JsonUtility.FromJson<ImagePoint>(
                response.response
            );


        point.x =
            Mathf.Clamp(
                point.x,
                0f,
                1000f
            );

        point.y =
            Mathf.Clamp(
                point.y,
                0f,
                1000f
            );


        Debug.Log(
            "VLM normalized target: " +
            point.x +
            ", " +
            point.y
        );


        RaycastFromVLM(
            point.x,
            point.y
        );
    }


    void RaycastFromVLM(
        float x,
        float y
    )
    {
        float viewportX =
            x / 1000f;

        float viewportY =
            1f - (y / 1000f);


        Debug.Log(
            "Unity viewport: " +
            viewportX +
            ", " +
            viewportY
        );


        Ray ray =
            captureCamera.ViewportPointToRay(
                new Vector3(
                    viewportX,
                    viewportY,
                    0
                )
            );


        Debug.DrawRay(
            ray.origin,
            ray.direction * 20f,
            Color.red,
            5f
        );


        if (
            Physics.Raycast(
                ray,
                out RaycastHit hit,
                20f
            )
        )
        {
            Debug.Log(
                "===== RAYCAST HIT =====\n" +
                "Object: " +
                hit.transform.name +
                "\n" +
                "Hit Position: " +
                hit.point +
                "\n" +
                "Object Position: " +
                hit.transform.position
            );
        }
        else
        {
            Debug.LogWarning(
                "Raycast hit nothing."
            );
        }
    }
}