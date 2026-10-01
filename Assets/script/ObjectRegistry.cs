using UnityEngine;

public class ObjectRegistry : MonoBehaviour
{
    [System.Serializable]
    public class SceneObject
    {
        public string objectName;
        public Transform objectTransform;
    }

    [SerializeField]
    private SceneObject[] objects;

    [SerializeField]
    private SceneObject[] targets;

    public Transform FindObject(string name)
    {
        return Find(objects, name);
    }

    public Transform FindTarget(string name)
    {
        return Find(targets, name);
    }

    private Transform Find(SceneObject[] list, string name)
    {
        string normalizedName = NormalizeName(name);

        foreach (SceneObject obj in list)
        {
            if (NormalizeName(obj.objectName) == normalizedName)
            {
                return obj.objectTransform;
            }
        }

        Debug.LogError("Cannot find: " + name);
        return null;
    }

    private string NormalizeName(string name)
    {
        return name
            .ToLower()
            .Replace(" ", "")
            .Replace("_", "");
    }
}