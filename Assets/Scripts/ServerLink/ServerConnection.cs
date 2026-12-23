// Talks to the Iron Veil server (the same addresses the browser game uses).
//
// Logging in:
//  - In a WebGL build that is hosted on the game's own website, the player is already logged in in the browser:
//    the browser sends the login cookie by itself. Nothing to do.
//  - In the Unity Editor: open "Iron Veil > Server Link login" and paste your session cookie (see README.md).
//    It is kept on this PC only (EditorPrefs), never in the project or on GitHub.
using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Networking;

namespace IronVeil.ServerLink
{
    public class ServerConnection
    {
        public const string PrefServerUrl = "IronVeil.ServerLink.Url";
        public const string PrefSession = "IronVeil.ServerLink.Session";

        public string BaseUrl { get; }
        public string LastError { get; private set; }

        // One game tab per account: the server knows this tab by this id (the browser game makes one too).
        readonly string tabId = "unity-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        readonly string sessionCookie;

        public ServerConnection(string baseUrl)
        {
            BaseUrl = ResolveBaseUrl(baseUrl);
#if UNITY_EDITOR
            sessionCookie = UnityEditor.EditorPrefs.GetString(PrefSession, "");
#else
            sessionCookie = "";
#endif
        }

        /// <summary>The server address: in a WebGL build on our website, the website itself; else the given one.</summary>
        static string ResolveBaseUrl(string fallback)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            var page = Application.absoluteURL;
            if (!string.IsNullOrEmpty(page) && Uri.TryCreate(page, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http"))
                return u.GetLeftPart(UriPartial.Authority);
#endif
#if UNITY_EDITOR
            var saved = UnityEditor.EditorPrefs.GetString(PrefServerUrl, "");
            if (!string.IsNullOrWhiteSpace(saved)) fallback = saved;
#endif
            return (fallback ?? "").TrimEnd('/');
        }

        /// <summary>GET a JSON address (path like "/api/maps/12/state/"); calls done(parsed JSON) or done(null) on failure.</summary>
        public IEnumerator GetJson(string path, Action<object, long> done)
        {
            using (var req = UnityWebRequest.Get(BaseUrl + path))
            {
                req.SetRequestHeader("X-IV-Tab", tabId);
                req.SetRequestHeader("Accept", "application/json");
#if !UNITY_WEBGL || UNITY_EDITOR
                if (!string.IsNullOrEmpty(sessionCookie))
                    req.SetRequestHeader("Cookie", "sessionid=" + sessionCookie);
#endif
                req.timeout = 15;
                yield return req.SendWebRequest();

                long code = req.responseCode;
                string text = req.downloadHandler != null ? req.downloadHandler.text : "";
                if (req.result != UnityWebRequest.Result.Success && code < 400)
                {
                    LastError = req.error;
                    done(null, code);
                    yield break;
                }
                if (text.TrimStart().StartsWith("<"))
                {
                    // an HTML page instead of JSON: not logged in (the login page), or the address is wrong
                    LastError = code == 404 ? "Not found (wrong map id, or not logged in / no access to this map)"
                                            : "Got a web page instead of game data: not logged in?";
                    done(null, code);
                    yield break;
                }
                object json = null;
                try { json = MiniJson.Parse(text); }
                catch (Exception e) { LastError = "Bad JSON from the server: " + e.Message; }
                if (code >= 400)
                    LastError = MiniJson.Str(MiniJson.Get(MiniJson.Obj(json), "error"), "HTTP " + code);
                else if (json != null)
                    LastError = null;
                done(code >= 400 ? null : json, code);
            }
        }
    }
}
