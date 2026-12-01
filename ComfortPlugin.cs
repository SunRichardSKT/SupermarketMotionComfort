using System;
using System.Diagnostics;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using Cinemachine;
using HarmonyLib;
using HutongGames.PlayMaker;
using StarterAssets;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace SupermarketMotionComfort
{
    [BepInPlugin(PluginId, "Supermarket Motion Comfort", Product.Version)]
    [BepInProcess("Supermarket Together.exe")]
    [DefaultExecutionOrder(10000)]
    public sealed class ComfortPlugin : BaseUnityPlugin
    {
        private const string PluginId = "local.supermarkettogether.motioncomfort";
        private static ComfortPlugin instance;

        private ConfigEntry<bool> active;
        private ConfigEntry<bool> centerDot;
        private ConfigEntry<bool> edgeCuesEnabled;
        private ConfigEntry<bool> disableMotionBlur;
        private ConfigEntry<bool> disableCameraNoise;
        private ConfigEntry<int> strength;
        private ConfigEntry<int> cameraHeightSetting;
        private ConfigEntry<KeyCode> toggleKey;
        private ConfigEntry<KeyCode> reportKey;
        private ConfigEntry<KeyCode> statisticsKey;
        private ConfigEntry<KeyCode> analyzerKey;
        private Task<string> reportJob;
        private GuestSales guestSales;
        private StoreAnalyzer analyzer;

        private Harmony harmony;
        private Camera playerCamera;
        private CustomCameraController cameraController;
        private CameraHeight cameraHeight;
        private FsmBool cameraHeightOptions;
        private EventSystem cameraHeightEvents;
        private bool cameraHeightEventsEnabled;
        private int cameraHeightPreview;
        private GUIStyle heightLabel, heightHeading, heightButton;
        private GameObject overlay;
        private RawImage edges;
        private Texture2D edgeTexture;
        private CanvasGroup edgeCues;
        private Texture2D cueTexture;
        private readonly RectTransform[] cueDots = new RectTransform[10];
        private int cueScreenHeight;
        private GUIStyle messageStyle;
        private Font messageFont;
        private string message;
        private float messageUntil;
        private bool drawDot;

        private bool hasPose;
        private Vector3 previousPosition;
        private Quaternion previousRotation;
        private float motionOpacity;

        private bool IsActive => isActiveAndEnabled && active.Value;

        private void Awake()
        {
            active = Config.Bind("Comfort", "Enabled", true, "Enable local comfort effects.");
            strength = Config.Bind("Comfort", "EdgeStrength", 2,
                new ConfigDescription("Dynamic edge dimming: 0 off, 1 light, 2 medium, 3 strong.",
                    new AcceptableValueRange<int>(0, 3)));
            centerDot = Config.Bind("Comfort", "CenterDot", true, "Display a small, stable center dot during normal play.");
            edgeCuesEnabled = Config.Bind("Comfort", "EdgeCues", true,
                "Fade in stationary reference dots at both edges when the camera moves.");
            disableMotionBlur = Config.Bind("Comfort", "DisableMotionBlur", true, "Disable URP motion blur.");
            disableCameraNoise = Config.Bind("Comfort", "DisableCameraNoise", true, "Suppress Cinemachine noise on the player view.");
            cameraHeightSetting = Config.Bind("Comfort", "CameraHeightOffsetCm", 0,
                new ConfigDescription("Vertical offset of the local first-person view in centimeters.",
                    new AcceptableValueRange<int>(CameraHeight.Minimum, CameraHeight.Maximum)));
            toggleKey = Config.Bind("Controls", "ToggleKey", KeyCode.F8,
                "Shift cycles edge dimming. Ctrl toggles the center dot. Alt toggles edge reference dots. Ctrl+Shift opens view height.");
            reportKey = Config.Bind("Reports", "ExportKey", KeyCode.F9,
                "Export a store snapshot for AI. Shift opens the newest finished report folder.");
            statisticsKey = Config.Bind("Reports", "StatisticsDeskKey", KeyCode.F10,
                "F10 reads guest sales quickly. Hold Shift to also read revenue, purchases, cost and store charts.");
            analyzerKey = Config.Bind("Reports", "AnalyzerKey", KeyCode.F7, "Open or close the in-game store analyzer.");

            instance = this;
            harmony = new Harmony(PluginId);
            guestSales = new GuestSales(harmony, Logger);
            analyzer = new StoreAnalyzer(Logger);
            var shelfKey = Config.Bind("Reports", "ShelfTransferKey", KeyCode.F6,
                "While a shelf guide is active, hold this key to transfer goods with the original box interaction.");
            analyzer.InstallShelfTransfer(harmony, shelfKey);
            PriceGunDefaults.Install(harmony, Config, Logger);
            try { AnalyzerPricing.Install(harmony); }
            catch (System.Exception error) { Logger.LogWarning("Could not pause native pricing machine input: " + error.Message); }
            Patch(typeof(MotionBlur), nameof(MotionBlur.IsActive), nameof(MotionBlurPrefix));
            Patch(typeof(CinemachineBasicMultiChannelPerlin),
                nameof(CinemachineBasicMultiChannelPerlin.MutateCameraState), nameof(CameraNoisePrefix));
            Logger.LogInfo($"Motion Comfort is ready. {toggleKey.Value}: toggle; Shift: dimming; Ctrl: center dot; Alt: edge dots.");
        }

        private void Patch(System.Type target, string method, string prefix)
        {
            try
            {
                harmony.Patch(AccessTools.Method(target, method),
                    prefix: new HarmonyMethod(typeof(ComfortPlugin), prefix));
            }
            catch (System.Exception error)
            {
                Logger.LogWarning($"Could not hook {target.Name}.{method}: {error.Message}");
            }
        }

        private static bool MotionBlurPrefix(ref bool __result)
        {
            if (!instance || !instance.IsActive || !instance.disableMotionBlur.Value)
                return true;

            __result = false;
            return false;
        }

        private static bool CameraNoisePrefix(CinemachineBasicMultiChannelPerlin __instance)
        {
            return !instance || !instance.IsActive || !instance.disableCameraNoise.Value ||
                !instance.cameraController ||
                __instance.VirtualCamera != instance.cameraController.cineVCamera;
        }

        private void Update()
        {
            analyzer.Tick();
            bool heightKey = Application.isFocused && Input.GetKeyDown(toggleKey.Value) &&
                (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) &&
                (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
            if (cameraHeightOptions != null && (!cameraHeight || !cameraHeight.IsFirstPerson() ||
                heightKey || Input.GetKeyDown(KeyCode.Escape)))
            {
                CloseCameraHeight();
                return;
            }
            if (Application.isFocused && Input.GetKeyDown(analyzerKey.Value))
            {
                CloseCameraHeight();
                analyzer.Toggle(ShowReportStatus);
            }
            UpdateReport();
            if (StoreAnalyzer.IsOpen || cameraHeightOptions != null)
                return;
            if (heightKey)
            {
                OpenCameraHeight();
                return;
            }
            if (!Input.GetKeyDown(toggleKey.Value))
                return;

            if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
            {
                centerDot.Value = !centerDot.Value;
                ShowMessage(centerDot.Value ? "中心点已开启" : "中心点已关闭");
            }
            else if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            {
                strength.Value = (strength.Value + 1) % 4;
                string[] labels = { "关闭", "轻", "中", "强" };
                ShowMessage("边缘遮罩 · " + labels[strength.Value]);
            }
            else if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))
            {
                edgeCuesEnabled.Value = !edgeCuesEnabled.Value;
                ShowMessage(edgeCuesEnabled.Value ? "边缘参照点已开启" : "边缘参照点已关闭");
            }
            else
            {
                active.Value = !active.Value;
                ShowMessage(active.Value ? "舒适模式已开启" : "舒适模式已关闭");
            }
        }

        private void UpdateReport()
        {
            try
            {
                guestSales.Tick(ShowReportStatus);
                if (Application.isFocused && Input.GetKeyDown(statisticsKey.Value))
                    guestSales.ToggleRead(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift), ShowReportStatus);
            }
            catch (Exception error)
            {
                Logger.LogError(error);
                ShowReportStatus("统计桌操作失败，请查看 Mod 日志");
            }

            if (reportJob != null && reportJob.IsCompleted)
            {
                try
                {
                    Logger.LogInfo("Exported store snapshot to " + reportJob.GetAwaiter().GetResult());
                    ShowMessage("店铺快照已导出 · Shift + " + reportKey.Value, false);
                }
                catch (Exception error)
                {
                    Logger.LogError(error);
                    ShowMessage("导出失败，请查看 Mod 日志", false);
                }
                finally
                {
                    reportJob = null;
                }
            }

            if (!Application.isFocused || !Input.GetKeyDown(reportKey.Value))
                return;

            try
            {
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                {
                    string path = StoreReport.Latest();
                    if (path == null)
                        ShowMessage("进入店铺后按 " + reportKey.Value + " 导出", false);
                    else
                        Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
                    return;
                }

                if (reportJob != null)
                {
                    ShowMessage("正在写入店铺快照", false);
                    return;
                }
                var snapshot = StoreSnapshot.Capture();
                if (snapshot == null)
                {
                    ShowMessage("请进入店铺并等待加载完成", false);
                    return;
                }
                int salesWindow = analyzer.SalesWindow;
                long reserve = analyzer.RestockReserve;
                reportJob = Task.Run(() => StoreReport.Write(snapshot, salesWindow, reserve));
            }
            catch (Exception error)
            {
                Logger.LogError(error);
                ShowMessage("店铺报告操作失败，请查看 Mod 日志", false);
            }
        }

        private void ShowReportStatus(string status) => ShowMessage(status, false);

        private void ShowMessage(string text, bool showComfortState = true)
        {
            message = showComfortState && !active.Value && text != "舒适模式已关闭" ? text + "（舒适模式已关闭）" : text;
            messageUntil = Time.unscaledTime + 2f;
        }

        private void BindCameraHeight()
        {
            var camera = cameraController ? cameraController.cineVCamera : null;
            if (cameraHeight && (!camera || cameraHeight.gameObject != camera.gameObject))
                ReleaseCameraHeight();
            if (!camera)
                return;
            if (!cameraHeight)
                cameraHeight = camera.gameObject.AddComponent<CameraHeight>();
            cameraHeight.Controller = cameraController;
            cameraHeight.Centimeters = cameraHeightOptions == null ? cameraHeightSetting.Value : cameraHeightPreview;
            cameraHeight.UpdateEquipment();
        }

        private void ReleaseCameraHeight()
        {
            if (!cameraHeight)
                return;
            cameraHeight.RestoreEquipment();
            cameraHeight.Centimeters = 0;
            cameraHeight.enabled = false;
            Destroy(cameraHeight);
            cameraHeight = null;
        }

        private void OpenCameraHeight()
        {
            var options = FsmVariables.GlobalVariables.FindFsmBool("InOptions");
            if (!cameraHeight || !cameraHeight.IsFirstPerson() || options == null || options.Value ||
                Cursor.visible || Cursor.lockState != CursorLockMode.Locked)
            {
                ShowMessage("请在店内第一人称视角调整高度。", false);
                return;
            }
            cameraHeightPreview = cameraHeightSetting.Value;
            cameraHeightOptions = options;
            options.Value = true;
            cameraHeightEvents = EventSystem.current;
            if (cameraHeightEvents)
            {
                cameraHeightEventsEnabled = cameraHeightEvents.enabled;
                cameraHeightEvents.enabled = false;
            }
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        private void CloseCameraHeight()
        {
            if (cameraHeightOptions == null)
                return;
            cameraHeightOptions.Value = false;
            cameraHeightOptions = null;
            if (cameraHeightEvents)
                cameraHeightEvents.enabled = cameraHeightEventsEnabled;
            cameraHeightEvents = null;
            if (cameraHeight && cameraHeight.IsFirstPerson())
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
            }
            cameraHeightSetting.Value = cameraHeightPreview;
        }

        private void EnsureMessageFont()
        {
            if (!messageFont)
                messageFont = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei" }, 22);
        }

        private void DrawCameraHeight()
        {
            if (heightLabel == null)
            {
                EnsureMessageFont();
                heightLabel = new GUIStyle(GUI.skin.label) { font = messageFont, fontSize = 16 };
                heightHeading = new GUIStyle(heightLabel) { fontSize = 22, fontStyle = FontStyle.Bold };
                heightButton = new GUIStyle(GUI.skin.button) { font = messageFont, fontSize = 15 };
            }
            Color color = GUI.color;
            float width = Mathf.Min(420, Screen.width - 24);
            var panel = new Rect((Screen.width - width) * .5f, Screen.height - 154, width, 132);
            GUI.color = new Color(.04f, .06f, .08f, .94f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;
            GUI.Label(new Rect(panel.x + 18, panel.y + 11, width - 36, 30), "视角高度", heightHeading);
            string height = cameraHeightPreview == 0 ? "原始高度" : $"{cameraHeightPreview:+0;-0} 厘米";
            GUI.Label(new Rect(panel.x + 18, panel.y + 44, 98, 24), height, heightLabel);
            cameraHeightPreview = Mathf.RoundToInt(GUI.HorizontalSlider(new Rect(panel.x + 120, panel.y + 49, width - 142, 18),
                cameraHeightPreview, CameraHeight.Minimum, CameraHeight.Maximum));
            if (GUI.Button(new Rect(panel.x + 18, panel.y + 85, 108, 30), "恢复原高", heightButton))
                cameraHeightPreview = 0;
            if (GUI.Button(new Rect(panel.xMax - 114, panel.y + 85, 96, 30), "完成", heightButton))
                CloseCameraHeight();
            GUI.color = color;
        }

        private void LateUpdate()
        {
            Camera main = Camera.main;
            if (main != playerCamera || (!main && cameraController))
            {
                playerCamera = main;
                cameraController = main ? main.GetComponent<CustomCameraController>() : null;
                ResetPose();
                if (cameraController)
                    Logger.LogInfo("Attached to the store camera.");
            }
            BindCameraHeight();

            var player = FirstPersonController.Instance;
            bool playing = IsActive && cameraController && cameraController.isActiveAndEnabled &&
                player && player.isActiveAndEnabled && Application.isFocused;
            bool freeLook = playing && player.allowPlayerInput && !cameraController.isInCameraEvent &&
                !cameraController.inEmoteEvent && !cameraController.inVehicle &&
                !Cursor.visible && Cursor.lockState == CursorLockMode.Locked;
            drawDot = freeLook && centerDot.Value;

            // Camera events can move while the cursor is unlocked. Keep the effects underneath the game UI.
            bool showEdges = playing && (freeLook || cameraController.isInCameraEvent ||
                cameraController.inEmoteEvent || cameraController.inVehicle) &&
                (strength.Value > 0 || edgeCuesEnabled.Value);
            if (!showEdges)
            {
                ResetPose();
                return;
            }

            if (!overlay)
                CreateOverlay();

            SampleCamera(playerCamera.transform, Time.unscaledDeltaTime);
        }

        private void SampleCamera(Transform view, float dt)
        {
            float targetOpacity = 0;
            if (hasPose && dt > 0.001f && dt < 0.25f)
            {
                float speed = Vector3.Distance(previousPosition, view.position) / dt;
                float turn = Quaternion.Angle(previousRotation, view.rotation) / dt;
                targetOpacity = Mathf.Max(Mathf.InverseLerp(0.7f, 6f, speed),
                    Mathf.InverseLerp(18f, 135f, turn));
            }

            previousPosition = view.position;
            previousRotation = view.rotation;
            hasPose = true;

            float fadeTime = targetOpacity > motionOpacity ? 0.085f : 0.38f;
            motionOpacity = Mathf.Lerp(motionOpacity, targetOpacity, 1f - Mathf.Exp(-dt / fadeTime));
            UpdateEdgeEffects();
        }

        private void ResetPose()
        {
            hasPose = false;
            motionOpacity = 0;
            if (edges)
                UpdateEdgeEffects();
        }

        private void CreateOverlay()
        {
            const int size = 192;
            edgeTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Motion Comfort edge mask",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    var point = new Vector2(2f * x / (size - 1) - 1f, 2f * y / (size - 1) - 1f);
                    float alpha = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.53f, 1f, point.magnitude));
                    pixels[y * size + x] = new Color32(0, 0, 0, (byte)Mathf.RoundToInt(255 * alpha));
                }
            }
            edgeTexture.SetPixels32(pixels);
            edgeTexture.Apply(false, true);

            overlay = new GameObject("Motion Comfort Overlay", typeof(RectTransform), typeof(Canvas));
            DontDestroyOnLoad(overlay);
            var canvas = overlay.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = -1000;

            var image = new GameObject("Edges", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            image.transform.SetParent(overlay.transform, false);
            edges = image.GetComponent<RawImage>();
            edges.rectTransform.anchorMin = Vector2.zero;
            edges.rectTransform.anchorMax = Vector2.one;
            edges.rectTransform.offsetMin = Vector2.zero;
            edges.rectTransform.offsetMax = Vector2.zero;
            edges.texture = edgeTexture;
            edges.raycastTarget = false;
            CreateEdgeCues();
            UpdateEdgeEffects();
        }

        private void CreateEdgeCues()
        {
            const int size = 24;
            cueTexture = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "Motion Comfort edge reference dot",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float radius = new Vector2(x + 0.5f - size / 2f, y + 0.5f - size / 2f).magnitude;
                    byte shade = (byte)Mathf.RoundToInt(224 * (1f - Mathf.InverseLerp(6.5f, 8.5f, radius)));
                    byte alpha = (byte)Mathf.RoundToInt(255 * (1f - Mathf.InverseLerp(8.5f, 11.5f, radius)));
                    pixels[y * size + x] = new Color32(shade, shade, shade, alpha);
                }
            }
            cueTexture.SetPixels32(pixels);
            cueTexture.Apply(false, true);

            var group = new GameObject("Edge Reference Dots", typeof(RectTransform), typeof(CanvasGroup));
            group.transform.SetParent(overlay.transform, false);
            var bounds = group.GetComponent<RectTransform>();
            bounds.anchorMin = Vector2.zero;
            bounds.anchorMax = Vector2.one;
            bounds.offsetMin = Vector2.zero;
            bounds.offsetMax = Vector2.zero;
            edgeCues = group.GetComponent<CanvasGroup>();
            edgeCues.blocksRaycasts = false;
            edgeCues.interactable = false;
            for (int index = 0; index < cueDots.Length; index++)
            {
                var dot = new GameObject("Reference Dot", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
                dot.transform.SetParent(group.transform, false);
                var image = dot.GetComponent<RawImage>();
                image.texture = cueTexture;
                image.raycastTarget = false;
                var anchor = new Vector2(index < 5 ? 0.045f : 0.955f, 0.31f + index % 5 * 0.095f);
                cueDots[index] = image.rectTransform;
                cueDots[index].anchorMin = cueDots[index].anchorMax = anchor;
                cueDots[index].anchoredPosition = Vector2.zero;
            }
        }

        private void UpdateEdgeEffects()
        {
            float peak = strength.Value == 0 ? 0f : strength.Value == 1 ? 0.28f : strength.Value == 2 ? 0.48f : 0.68f;
            float edgeOpacity = peak * motionOpacity;
            edges.enabled = edgeOpacity > 0.003f;
            if (edges.enabled)
                edges.color = new Color(1, 1, 1, edgeOpacity);

            float cueOpacity = edgeCuesEnabled.Value ? 0.32f * motionOpacity : 0f;
            bool visible = cueOpacity > 0.004f;
            if (edgeCues.gameObject.activeSelf != visible)
                edgeCues.gameObject.SetActive(visible);
            if (!visible)
                return;

            edgeCues.alpha = cueOpacity;
            int height = Screen.height;
            if (cueScreenHeight != height)
            {
                cueScreenHeight = height;
                float diameter = Mathf.Clamp(Mathf.Round(height / 135f), 5, 14);
                foreach (var dot in cueDots)
                    dot.sizeDelta = Vector2.one * diameter;
            }
        }

        private void OnGUI()
        {
            analyzer?.Draw();
            analyzer?.DrawShelfGuide();
            if (cameraHeightOptions != null && Application.isFocused)
            {
                DrawCameraHeight();
                return;
            }
            if (Event.current.type != EventType.Repaint || !Application.isFocused)
                return;

            Color previous = GUI.color;
            if (drawDot)
            {
                float size = Mathf.Clamp(Mathf.Round(Screen.height / 360f), 2, 6);
                float x = Mathf.Floor((Screen.width - size) * 0.5f);
                float y = Mathf.Floor((Screen.height - size) * 0.5f);
                GUI.color = new Color(0, 0, 0, 0.8f);
                GUI.DrawTexture(new Rect(x - 1, y - 1, size + 2, size + 2), Texture2D.whiteTexture);
                GUI.color = new Color(1, 1, 1, 0.9f);
                GUI.DrawTexture(new Rect(x, y, size, size), Texture2D.whiteTexture);
            }

            if (Time.unscaledTime < messageUntil)
            {
                int fontSize = Mathf.Clamp(Mathf.RoundToInt(Screen.height / 45f), 16, 30);
                if (messageStyle == null)
                {
                    EnsureMessageFont();
                    messageStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, font = messageFont };
                }

                messageStyle.fontSize = fontSize;
                float width = Mathf.Min(Screen.width - 24, Mathf.Max(fontSize * 16,
                    messageStyle.CalcSize(new GUIContent(message)).x + fontSize * 2));
                var rect = new Rect((Screen.width - width) * 0.5f, Screen.height * 0.1f, width, fontSize * 2);
                GUI.color = new Color(0.04f, 0.06f, 0.08f, 0.86f);
                GUI.DrawTexture(rect, Texture2D.whiteTexture);
                GUI.color = Color.white;
                GUI.Label(rect, message, messageStyle);
            }
            GUI.color = previous;
        }

        private void OnDisable()
        {
            CloseCameraHeight();
            ReleaseCameraHeight();
            analyzer?.Close();
            drawDot = false;
            ResetPose();
        }

        private void OnDestroy()
        {
            analyzer?.Dispose();
            harmony?.UnpatchSelf();
            if (instance == this)
                instance = null;
            if (overlay)
                Destroy(overlay);
            if (edgeTexture)
                Destroy(edgeTexture);
            if (cueTexture)
                Destroy(cueTexture);
            if (messageFont)
                Destroy(messageFont);
        }
    }
}
