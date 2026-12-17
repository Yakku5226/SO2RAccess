#if DEBUG
using Il2CppCommon;
using Il2CppGame;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.U2D;

namespace SO2RAccess
{
    /// <summary>
    /// Developer export for writing appearance descriptions: saves the status screen
    /// picture of every party member, and the dialogue portraits of other characters
    /// together with the name the game shows for them. Request word "?portraits",
    /// optionally followed by the story events whose speakers are wanted.
    /// </summary>
    public static partial class MovieCapture
    {
        private const string PortraitRequest = "?portraits";
        private const float LoadTimeoutSeconds = 3f;

        private static string PortraitFolder => Path.Combine(DataFolder, OutputFolderName, "portraits");

        private static IEnumerator ExportPortraits(string[] request)
        {
            Directory.CreateDirectory(PortraitFolder);
            for (var id = PlayerID.CLAUDE; id < PlayerID.MAX; id++)
            {
                Sprite picture = null;
                Action<Sprite> onLoad = sprite => picture = sprite;
                GameUIManager.Instance.LoadCharacterStatusImage(id, onLoad, StatusPictureType.NEW);
                float deadline = Time.unscaledTime + LoadTimeoutSeconds;
                while (picture == null && Time.unscaledTime < deadline) yield return null;
                string name = ParameterManager.Instance.GetCharacterFirstName(id);
                Log($"PORTRAIT {id} name='{name}' {(picture == null ? "no picture" : picture.name)}");
                if (picture != null) SaveTexture($"player_{id}", picture.texture);
            }

            var speakers = new Dictionary<string, string>();
            for (int i = 1; i < request.Length; i++) yield return CollectSpeakers(request[i], speakers);
            foreach (var speaker in speakers) Log($"SPEAKER {speaker.Value}");

            // The portraits' own file names come from the events' resource table.
            var portraits = new SortedSet<string>();
            var resources = ParameterManager.Instance.eventResourcesParameter.param;
            for (int i = 0; i < resources.Count; i++)
                if (resources[i].Type == EventDefine.EventResourceType.StandingPicture) portraits.Add(resources[i].Name);
            Log($"PORTRAIT FILES {portraits.Count}: {string.Join(", ", portraits)}");
            foreach (string portrait in portraits) yield return ExportFace(portrait);
        }

        /// <summary>Notes every portrait an event uses, with the speaker's shown name.</summary>
        private static IEnumerator CollectSpeakers(string eventName, Dictionary<string, string> speakers)
        {
            string path = ResourcePath.GetScenarioMessagePath(eventName, "en");
            ResourceManager.Instance.LoadResourceRequest(path, ResourceManager.LoadCategory.Event);
            yield return WaitForResource(path);
            ScriptableScenarioMessage messages = null;
            Action<ScriptableScenarioMessage> read = asset => messages = asset;
            ResourceManager.Instance.GetResource<ScriptableScenarioMessage>(path, read);
            if (messages?.param == null) { Log($"{eventName}: no messages"); yield break; }

            var parameters = ParameterManager.Instance;
            var before = parameters.scenarioMessage;
            parameters.scenarioMessage = messages;
            for (int i = 0; i < messages.param.Count; i++)
            {
                var message = messages.param[i];
                string nameID = message.CharaNameID;
                if (string.IsNullOrEmpty(nameID) || speakers.ContainsKey(nameID)) continue;
                UICommon.GetScenarioMessage(message.MessageID, out _, out string talker, out _);
                speakers[nameID] = $"nameID='{nameID}' name='{talker}' event={eventName}";
            }
            parameters.scenarioMessage = before;
        }

        private static IEnumerator ExportFace(string faceID)
        {
            string path = ResourcePath.GetEventStandingPictureSpriteAtlasPath(faceID);
            ResourceManager.Instance.LoadResourceRequest(path, ResourceManager.LoadCategory.Event);
            yield return WaitForResource(path);
            SpriteAtlas atlas = null;
            Action<SpriteAtlas> read = asset => atlas = asset;
            if (ResourceManager.Instance.IsResourceLoaded(path)) ResourceManager.Instance.GetResource<SpriteAtlas>(path, read);
            if (atlas == null) { Log($"FACE '{faceID}' -> '{path}' not loaded"); yield break; }

            var sprites = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Sprite>(atlas.spriteCount);
            int count = atlas.GetSprites(sprites);
            var saved = new HashSet<string>();
            for (int i = 0; i < count; i++)
            {
                var texture = sprites[i].texture;
                if (saved.Add(texture.name)) SaveTexture($"face_{faceID}_{saved.Count}", texture);
            }
            Log($"FACE '{faceID}' -> '{path}' {count} sprites, {saved.Count} textures");
        }

        private static IEnumerator WaitForResource(string path)
        {
            float deadline = Time.unscaledTime + LoadTimeoutSeconds;
            while (!ResourceManager.Instance.IsResourceLoaded(path) && Time.unscaledTime < deadline) yield return null;
        }

        /// <summary>Saves a game texture as PNG through a render copy; the originals are not readable.</summary>
        private static void SaveTexture(string name, Texture texture)
        {
            var copy = RenderTexture.GetTemporary(texture.width, texture.height, 0);
            var readable = new Texture2D(texture.width, texture.height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            Graphics.Blit(texture, copy);
            RenderTexture.active = copy;
            readable.ReadPixels(new Rect(0, 0, texture.width, texture.height), 0, 0);
            readable.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(copy);
            File.WriteAllBytes(Path.Combine(PortraitFolder, name + ".png"), ImageConversion.EncodeToPNG(readable));
            UnityEngine.Object.Destroy(readable);
        }
    }
}
#endif
