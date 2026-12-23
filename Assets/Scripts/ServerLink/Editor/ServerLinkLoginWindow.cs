// Iron Veil > Server Link login: where the server link logs in while testing in the Unity Editor.
// The session cookie is saved in EditorPrefs on THIS PC only: it is never written into the project, a scene or GitHub.
using UnityEditor;
using UnityEngine;

namespace IronVeil.ServerLink.EditorTools
{
    public class ServerLinkLoginWindow : EditorWindow
    {
        string url, session;
        bool show;

        [MenuItem("Iron Veil/Server Link login")]
        static void Open() => GetWindow<ServerLinkLoginWindow>(true, "Server Link login");

        void OnEnable()
        {
            url = EditorPrefs.GetString(ServerConnection.PrefServerUrl, "");
            session = EditorPrefs.GetString(ServerConnection.PrefSession, "");
        }

        void OnGUI()
        {
            EditorGUILayout.HelpBox(
                "1. Log in to the game in your browser.\n" +
                "2. Press F12 > Application (Chrome/Edge) or Storage (Firefox) > Cookies > the game's address.\n" +
                "3. Copy the value of 'sessionid' and paste it below.\n\n" +
                "It stays on this PC only. Treat it like a password: never share it or put it in a file. " +
                "Logging out in the browser makes it stop working.", MessageType.Info);
            url = EditorGUILayout.TextField(new GUIContent("Server address", "Empty = the address set on the ServerWorldView"), url);
            show = EditorGUILayout.Toggle("Show session", show);
            session = show ? EditorGUILayout.TextField("sessionid", session) : EditorGUILayout.PasswordField("sessionid", session);
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Save"))
                {
                    EditorPrefs.SetString(ServerConnection.PrefServerUrl, (url ?? "").Trim());
                    EditorPrefs.SetString(ServerConnection.PrefSession, (session ?? "").Trim());
                    ShowNotification(new GUIContent("Saved on this PC"));
                }
                if (GUILayout.Button("Forget"))
                {
                    EditorPrefs.DeleteKey(ServerConnection.PrefSession);
                    session = "";
                    ShowNotification(new GUIContent("Session removed"));
                }
            }
        }
    }
}
