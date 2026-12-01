using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class PortfolioStartup
{
    public static void OpenMainMenu()
    {
        const string scenePath = "Assets/Scenes/MainMenu.unity";
        if (SceneManager.GetActiveScene().path != scenePath)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.isDirty || string.IsNullOrEmpty(scene.path))
                    continue;

                if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                    return;

                break;
            }

            EditorSceneManager.OpenScene(scenePath);
        }

        if (!Application.isBatchMode)
            EditorApplication.ExecuteMenuItem("Window/General/Game");

        Debug.Log("[PortfolioStartup] Opened " + SceneManager.GetActiveScene().path);
    }
}
