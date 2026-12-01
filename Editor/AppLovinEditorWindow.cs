using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Unity.AppLovin.Editor
{
    /// <summary>
    /// Cửa sổ cấu hình AppLovin MAX Mediation trong Unity Editor:
    /// - Thêm scoped registry của AppLovin vào Packages/manifest.json
    /// - Soạn SDK Key / Ad Unit ID và ghi vào Assets/Resources/Info*.json. Chỉ sửa các khoá của AppLovin,
    ///   giữ nguyên mọi khoá khác trong file (AdjustToken, AppsFlyer...).
    /// - Bật / tắt việc package SE7EN tự khởi tạo MAX và báo doanh thu ("SE7ENManageMax").
    /// </summary>
    public class AppLovinEditorWindow : EditorWindow
    {
        private static readonly string[] ConfigFiles =
        {
            "Assets/Resources/Info_Android.json",
            "Assets/Resources/Info.json",
            "Assets/Resources/Info_iOS.json",
        };

        // File AAR lỗi mà bản 1.0.3 trở về trước chép vào project (nút "Copy Android AAR Plugins", đã bỏ).
        private const string LegacyAarPath = "Assets/Plugins/Android/ads_resource.aar";

        private string _sdkKey = "";
        private string _appOpenId = "";
        private string _bannerId = "";
        private string _interstitialId = "";
        private string _rewardedId = "";
        private string _mrecId = "";
        private BannerPosition _bannerPos = BannerPosition.BottomCenter;
        private bool _manageMax;
        private string _targetExportPath = ConfigFiles[0];
        private Vector2 _scrollPos;

        [MenuItem("Unity Core/AppLovin MAX/Integration & Mediation Setup", false, 14)]
        public static void ShowWindow()
        {
            var window = GetWindow<AppLovinEditorWindow>("AppLovin MAX Setup");
            window.minSize = new Vector2(520, 600);
            window.Show();
        }

        private void OnEnable()
        {
            // Mở đúng file mà game đang dùng: Info_Android.json → Info.json → Info_iOS.json.
            foreach (var f in ConfigFiles)
            {
                if (File.Exists(FullPath(f))) { _targetExportPath = f; break; }
            }
            LoadCurrentSettings();
        }

        private static string FullPath(string assetPath) => Path.GetFullPath(Path.Combine(Application.dataPath, "..", assetPath));

        private void LoadCurrentSettings()
        {
            _sdkKey = _appOpenId = _bannerId = _interstitialId = _rewardedId = _mrecId = "";
            _bannerPos = BannerPosition.BottomCenter;
            _manageMax = false;
            try
            {
                string fullPath = FullPath(_targetExportPath);
                if (!File.Exists(fullPath)) return;
                string json = File.ReadAllText(fullPath);
                _sdkKey = ExtractValue(json, "SDKMax", "SdkKey");
                _appOpenId = ExtractValue(json, "AppOpen", "AppOpenId");
                _bannerId = ExtractValue(json, "Banner", "BannerId");
                _interstitialId = ExtractValue(json, "Interstitial", "InterstitialId");
                _rewardedId = ExtractValue(json, "Rewarded", "RewardedId");
                _mrecId = ExtractValue(json, "MREC", "Mrec", "MRec", "MrecId");
                if (Enum.TryParse(ExtractValue(json, "BannerPosition"), true, out BannerPosition pos)) _bannerPos = pos;
                _manageMax = string.Equals(ExtractValue(json, AppLovinConfig.ManageMaxKey), "true", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AppLovinEditor] Lỗi đọc file config: {ex.Message}");
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(10);
            GUILayout.Label("Unity AppLovin MAX Mediation Setup", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Cấu hình SDK Key / Ad Unit ID cho AppLovin MAX và chọn ai khởi tạo MAX: package SE7EN hay code quảng cáo riêng của game.", MessageType.Info);

            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);

            // 1. Scoped registry
            EditorGUILayout.Space(6);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("1. Cài Đặt SDK", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox("Thêm registry của AppLovin vào Packages/manifest.json. Cách dễ hơn: Unity Core > Package Manager Hub > tab Plugins > AppLovin MAX SDK > Install.", MessageType.None);
            if (GUILayout.Button("Thêm Scoped Registries", GUILayout.Height(28)))
            {
                AppLovinUpmManifest.EnsureAppLovinScopedRegistries();
                EditorUtility.DisplayDialog("Thành công", "Đã thêm AppLovin & OpenUPM Scoped Registries vào Packages/manifest.json!", "OK");
            }
            if (File.Exists(FullPath(LegacyAarPath)))
            {
                EditorGUILayout.HelpBox($"Project còn {LegacyAarPath} do bản cũ của package chép vào. File này hỏng (đường dẫn bên trong dùng dấu \\) và làm build Android lỗi; AppLovin MAX không cần nó.", MessageType.Error);
                if (GUILayout.Button("Xoá ads_resource.aar khỏi project", GUILayout.Height(26))) DeleteLegacyAar();
            }
            EditorGUILayout.EndVertical();

            // 2. Ai khởi tạo MAX
            EditorGUILayout.Space(8);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("2. Ai Khởi Tạo AppLovin MAX", EditorStyles.boldLabel);
            _manageMax = EditorGUILayout.ToggleLeft("Package SE7EN khởi tạo MAX, tải / hiển thị quảng cáo và báo doanh thu", _manageMax);
            EditorGUILayout.HelpBox(_manageMax
                ? "Bật: package gọi MaxSdk.InitializeSdk và báo doanh thu mỗi lượt hiển thị lên Firebase / Adjust / AppsFlyer. Game KHÔNG được tự khởi tạo MAX hay tự báo doanh thu nữa, nếu không doanh thu bị đếm hai lần."
                : "Tắt (mặc định): package không khởi tạo MAX, không nhận callback doanh thu; AdsService chạy chế độ giả lập. Chọn khi game đã có code quảng cáo riêng.",
                _manageMax ? MessageType.Warning : MessageType.None);
            EditorGUILayout.EndVertical();

            // 3. Ad Unit IDs
            EditorGUILayout.Space(8);
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            GUILayout.Label("3. SDK Key & Ad Unit IDs", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("File cấu hình:", GUILayout.Width(90));
            foreach (var f in ConfigFiles)
            {
                bool on = _targetExportPath == f;
                if (GUILayout.Toggle(on, Path.GetFileName(f), EditorStyles.miniButton) && !on)
                {
                    _targetExportPath = f;
                    LoadCurrentSettings();
                    GUI.FocusControl(null);
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField(File.Exists(FullPath(_targetExportPath))
                ? $"Đang sửa {_targetExportPath} (chỉ đổi các khoá của AppLovin, giữ nguyên các khoá khác)."
                : $"{_targetExportPath} chưa có, sẽ được tạo khi lưu.", EditorStyles.wordWrappedMiniLabel);

            _sdkKey = EditorGUILayout.TextField("AppLovin SDK Key:", _sdkKey);
            _appOpenId = EditorGUILayout.TextField("App Open Ad Unit ID:", _appOpenId);
            _bannerId = EditorGUILayout.TextField("Banner Ad Unit ID:", _bannerId);
            _interstitialId = EditorGUILayout.TextField("Interstitial Ad Unit ID:", _interstitialId);
            _rewardedId = EditorGUILayout.TextField("Rewarded Ad Unit ID:", _rewardedId);
            _mrecId = EditorGUILayout.TextField("MREC Ad Unit ID (tuỳ chọn):", _mrecId);
            _bannerPos = (BannerPosition)EditorGUILayout.EnumPopup("Vị trí Banner mặc định:", _bannerPos);

            EditorGUILayout.Space(6);
            if (GUILayout.Button("💾 Lưu Cấu Hình Vào Resources", GUILayout.Height(36)))
            {
                SaveConfigToResources();
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.EndScrollView();
        }

        private void DeleteLegacyAar()
        {
            if (!EditorUtility.DisplayDialog("Xoá ads_resource.aar?", $"Xoá {LegacyAarPath} khỏi project. AppLovin MAX không dùng file này.", "Xoá", "Huỷ")) return;
            if (AssetDatabase.DeleteAsset(LegacyAarPath)) Debug.Log($"[AppLovinEditor] Đã xoá {LegacyAarPath}");
            else EditorUtility.DisplayDialog("Lỗi", $"Không xoá được {LegacyAarPath}. Xoá tay trong cửa sổ Project.", "OK");
        }

        private void SaveConfigToResources()
        {
            try
            {
                string fullPath = FullPath(_targetExportPath);
                string dir = Path.GetDirectoryName(fullPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);

                // Ghi đè từng khoá trong file đang có, KHÔNG viết lại cả file: Info*.json còn chứa khoá của
                // các SDK khác (AdjustToken, AppsFlyer...).
                string json = File.Exists(fullPath) ? File.ReadAllText(fullPath) : "{\n}\n";
                json = SetValue(json, "SDKMax", _sdkKey, "SdkKey");
                json = SetValue(json, "AppOpen", _appOpenId, "AppOpenId");
                json = SetValue(json, "Banner", _bannerId, "BannerId");
                json = SetValue(json, "Interstitial", _interstitialId, "InterstitialId");
                json = SetValue(json, "Rewarded", _rewardedId, "RewardedId");
                // Không có MREC thì không thêm khoá rỗng vào file.
                if (!string.IsNullOrEmpty(_mrecId) || !string.IsNullOrEmpty(ExtractValue(json, "MREC", "Mrec", "MRec", "MrecId"))) json = SetValue(json, "MREC", _mrecId, "Mrec", "MRec", "MrecId");
                json = SetValue(json, "BannerPosition", _bannerPos.ToString());
                json = SetValue(json, AppLovinConfig.ManageMaxKey, _manageMax ? "true" : "false");

                File.WriteAllText(fullPath, json, new UTF8Encoding(false));
                bool syncedToMax = SyncSdkKeyToIntegrationManager(_sdkKey);
                AssetDatabase.Refresh();
                EditorUtility.DisplayDialog("Thành công", $"Đã lưu cấu hình AppLovin vào {_targetExportPath} (các khoá khác giữ nguyên)." +
                    (syncedToMax ? "\n\nSDK Key cũng đã được ghi vào AppLovin Integration Manager (AppLovinSettings)." : ""), "OK");
            }
            catch (Exception ex)
            {
                EditorUtility.DisplayDialog("Lỗi", $"Lỗi ghi file cấu hình: {ex.Message}", "OK");
            }
        }

        // AppLovin đã đánh dấu MaxSdk.SetSdkKey là lỗi thời: SDK Key phải nằm trong AppLovin Integration Manager
        // (asset AppLovinSettings) để lúc build được ghi vào AndroidManifest / Info.plist. Ghi giúp khi project có MAX SDK.
        // Dùng reflection vì AppLovinSettings nằm trong assembly Editor của MAX, có thể chưa được cài.
        private static bool SyncSdkKeyToIntegrationManager(string sdkKey)
        {
            if (string.IsNullOrEmpty(sdkKey)) return false;
            try
            {
                var settingsType = Type.GetType("AppLovinSettings, MaxSdk.Scripts.IntegrationManager.Editor");
                var instance = settingsType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as UnityEngine.Object;
                var keyProperty = settingsType?.GetProperty("SdkKey", BindingFlags.Public | BindingFlags.Instance);
                if (instance == null || keyProperty == null) return false;

                if ((string)keyProperty.GetValue(instance) != sdkKey)
                {
                    keyProperty.SetValue(instance, sdkKey);
                    EditorUtility.SetDirty(instance);
                    AssetDatabase.SaveAssets();
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AppLovinEditor] Không ghi được SDK Key vào AppLovin Integration Manager: {ex.Message}");
                return false;
            }
        }

        // Chỉ khoá cấp ngoài cùng, đúng hoa thường (AppLovinInfoJson): dữ liệu riêng của game lồng bên trong file,
        // vd. "data": { "max": { "sdkKey", "banner" } }, không bị đọc nhầm hay ghi đè.
        private static string SetValue(string json, string key, string value, params string[] aliases) =>
            AppLovinInfoJson.Set(json, key, value, aliases);

        private static string ExtractValue(string json, params string[] keys) => AppLovinInfoJson.Get(json, keys);
    }
}
