using UnityEngine.Scripting;

// Không code nào của game tham chiếu tới assembly này: adapter tự đăng ký qua [RuntimeInitializeOnLoadMethod].
// Thiếu dòng dưới, khi build (managed stripping) Unity bỏ cả assembly và AdsService chạy giả lập trên thiết bị.
// File link.xml đặt trong package không được Unity dùng, nên không thay được dòng này.
[assembly: AlwaysLinkAssembly]

// Phiên bản package, để chế độ chẩn đoán (DiagnosticsMode) in ra lúc chạy. PHẢI trùng "version" trong package.json:
// Editor của com.se7en.core cảnh báo khi hai số lệch nhau.
[assembly: Unity.Core.Logging.Se7enPackage("com.se7en.applovin", "1.1.0")]
