using System;
using System.IO;
using System.Runtime.Serialization;
using RiMCP.Bridge;
using RiMCP.Command;
using UnityEngine;
using Verse;

namespace RiMCP.Read
{
    // Captures the live rendered game viewport to a PNG under <SaveDataFolder>/RiMCP/screenshots/,
    // optionally jumping and zooming the camera to a target cell first.
    internal static class ScreenshotReadService
    {
        public static BridgeResponse CaptureScreenshot(BridgeRequest request, RouteMatch route)
        {
            ScreenshotBody body = CommandUtil.ReadBody<ScreenshotBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null || context.Map == null)
            {
                throw new BridgeException(409, "No map is loaded.");
            }
            Map map = context.Map;

            CameraDriver cam = Find.CameraDriver;
            if (cam == null)
            {
                throw new BridgeException(409, "CameraDriver is not available.");
            }

            if (body.X.HasValue && body.Z.HasValue)
            {
                IntVec3 target = new IntVec3(body.X.Value, 0, body.Z.Value);
                if (!target.InBounds(map))
                {
                    throw new CommandException(400, "Target cell is outside the map.");
                }
                if (Find.CurrentMap != map)
                {
                    Current.Game.CurrentMap = map;
                }
                cam.JumpToCurrentMapLoc(target);
            }

            if (body.ZoomSize.HasValue)
            {
                float size = Math.Max(11f, Math.Min(60f, body.ZoomSize.Value));
                cam.SetRootSize(size);
            }

            string dir = Path.Combine(GenFilePaths.SaveDataFolderPath, "RiMCP", "screenshots");
            Directory.CreateDirectory(dir);
            string fileName = string.IsNullOrWhiteSpace(body.Name)
                ? "shot_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff") + ".png"
                : SanitizeName(body.Name) + ".png";
            string fullPath = Path.Combine(dir, fileName);

            ScreenCapture.CaptureScreenshot(fullPath);

            IntVec3 pos = cam.MapPosition;
            return CommandEnvelope.Ok(context, false, Dto.Obj(
                Dto.Field("path", fullPath),
                Dto.Field("cameraPosition", Dto.Obj(Dto.Field("x", pos.x), Dto.Field("z", pos.z))),
                Dto.Field("zoomSize", Math.Round(cam.RootSize, 2)),
                Dto.Field("note", "Screenshot queued via ScreenCapture.CaptureScreenshot and written at end of the rendered frame; ensure the game is not minimized and wait briefly before reading.")));
        }

        private static string SanitizeName(string raw)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = raw.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0 || chars[i] == '.' || chars[i] == '/' || chars[i] == '\\')
                {
                    chars[i] = '_';
                }
            }
            string s = new string(chars);
            return string.IsNullOrWhiteSpace(s) ? "shot" : s;
        }

        [DataContract]
        private sealed class ScreenshotBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "x")] public int? X { get; set; }
            [DataMember(Name = "z")] public int? Z { get; set; }
            [DataMember(Name = "zoomSize")] public float? ZoomSize { get; set; }
            [DataMember(Name = "name")] public string Name { get; set; }
        }
    }
}
