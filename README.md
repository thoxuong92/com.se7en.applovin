# Unity AppLovin MAX Service (UPM Package)

Package module tích hợp giải pháp trung gian quảng cáo (**Mediation Ads Service**) từ **AppLovin MAX** (hỗ trợ Google AdMob, Unity Ads, Mintegral, IronSource, Vungle, InMobi,...) cho **Unity Core Framework**.

Được tích hợp sẵn với kiến trúc **Pluggable Service Bridge** (`Unity.Core`), tự động bắt doanh thu quảng cáo (Impression-level Ad Revenue) và gửi sang các dịch vụ Tracking (`Adjust`, `Firebase`, `AppsFlyer`) một cách mượt mà và an toàn.

---

## 🚀 Các Tính Năng Nổi Bật

1. **Đầy Đủ Định Dạng Quảng Cáo (Ad Formats)**:
   - App Open Ads (AOA)
   - Banner Ads & MRec
   - Interstitial Ads
   - Rewarded Ads

2. **Tự Động Bắn Doanh Thu Doanh Số (ILR)**:
   - Tự động bắt sự kiện `OnAdRevenuePaid` của MAX và đóng gói vào `AdRevenueInfo` của `Unity.Core.Services.Ads`.
   - Chuyển tiếp tới tất cả `ITrackingProvider` đã đăng ký (`Adjust`, `Firebase`, `AppsFlyer`).

3. **Unity Editor Setup Tool & Scoped Registries**:
   - Menu: **`Unity Core > AppLovin MAX > Integration & Mediation Setup`**.
   - Tự động cấu hình Scoped Registries cho AppLovin và OpenUPM trong `Packages/manifest.json`.
   - Ghi SDK Key / Ad Unit ID vào `Assets/Resources/Info_Android.json` (hoặc `Info.json`, `Info_iOS.json`). Chỉ sửa các khoá cấp ngoài cùng của AppLovin (`SDKMax`, `AppOpen`, `Banner`, `Interstitial`, `Rewarded`, `BannerPosition`, `SE7ENManageMax`), giữ nguyên mọi khoá khác như `AdjustToken` và mọi dữ liệu lồng bên trong (vd. `data.max.sdkKey` của game). Tên khoá phân biệt hoa thường.

4. **IL2CPP Stripping Safe**:
   - Kèm file `link.xml` bảo vệ các symbol của MAX SDK khi build release với Managed Stripping Level = High.

---

## ⚠️ Ai Khởi Tạo AppLovin MAX (tránh đếm doanh thu hai lần)

Callback doanh thu của MAX (`OnAdRevenuePaidEvent`) là sự kiện tĩnh dùng chung: ai gắn vào cũng nhận doanh thu của **mọi** quảng cáo hiển thị. Nếu game đã có code quảng cáo riêng (tự gọi `MaxSdk.InitializeSdk` và tự báo doanh thu) mà package cũng khởi tạo MAX, mỗi lượt hiển thị bị báo doanh thu **hai lần** lên Firebase / Adjust / AppsFlyer.

Vì vậy package chỉ khởi tạo MAX khi được bật rõ ràng:

| `SE7ENManageMax` trong `Info*.json` | Package làm gì |
|---|---|
| không có / `"false"` (mặc định) | Không khởi tạo MAX, không gắn callback doanh thu. `AdsService` chạy chế độ giả lập. Dùng khi game có code quảng cáo riêng. |
| `"true"` | Khởi tạo MAX bằng `SDKMax`, tự tải / hiển thị quảng cáo và báo doanh thu. Khi đó code của game **không** được tự khởi tạo MAX hay tự báo doanh thu. |

Bật / tắt bằng ô **"Package SE7EN khởi tạo MAX…"** trong cửa sổ Setup rồi bấm **Lưu Cấu Hình Vào Resources**.

Bản 1.0.3 trở về trước có nút **Copy Android AAR Plugins** chép `ads_resource.aar` vào `Assets/Plugins/Android/`. File đó hỏng (đường dẫn trong file dùng dấu `\`) và làm build Android lỗi; từ 1.0.4 nút này bị bỏ, cửa sổ Setup hiện nút **Xoá ads_resource.aar khỏi project** nếu còn file cũ.

---

## 📦 Cài Đặt Vào Dự Án

Package được phát hành lên registry UPM riêng của SE7EN: `https://upm.se7engames.com` (cần đăng nhập). Cách đăng nhập registry (`npm login` + `.upmconfig.toml`) xem ở README của [com.se7en.core](https://github.com/thoxuong92/com.se7en.core).

### Cách 1: Qua Package Manager Hub (Khuyên Dùng)
Cài `com.se7en.core` trước, mở **`Unity Core > Package Manager Hub`** rồi bấm **Install** ở module này. Hub tự thêm scoped registry và cài bản mới nhất.

### Cách 2: Qua file `Packages/manifest.json`
```json
{
  "scopedRegistries": [
    {
      "name": "SE7EN",
      "url": "https://upm.se7engames.com",
      "scopes": ["com.se7en"]
    }
  ],
  "dependencies": {
    "com.se7en.core": "1.0.4",
    "com.se7en.applovin": "1.0.2"
  }
}
```

### Cách 3: Qua Git URL (dự phòng, không cần đăng nhập registry)
```json
{
  "dependencies": {
    "com.se7en.core": "https://github.com/thoxuong92/com.se7en.core.git",
    "com.se7en.applovin": "https://github.com/thoxuong92/com.se7en.applovin.git"
  }
}
```

### Phát hành phiên bản mới
Tăng `version` trong `package.json`, ghi `CHANGELOG.md`, rồi push lên `main`. Workflow `Publish UPM` tự publish lên registry (cần secret `UPM_TOKEN`). Quy tắc `.meta`, thư mục `~` và xử lý sự cố: xem mục **Phát Hành Phiên Bản Mới** trong README của [com.se7en.core](https://github.com/thoxuong92/com.se7en.core).

---

## 🛠️ Hướng Dẫn Gọi Quảng Cáo

```csharp
using Unity.Core.Services.Ads;

// Hiển thị Interstitial
if (AdsService.CanShowInterstitial)
{
    AdsService.ShowInterstitial("level_complete", () => {
        // Tiếp tục gameplay
    });
}

// Hiển thị Rewarded
AdsService.ShowRewarded("free_coins", (rewardReceived) => {
    if (rewardReceived) {
        // Cộng xu cho người chơi
    }
});
```

---

## 👨‍💻 Tác Giả & Bản Quyền
- **Tác giả**: **SE7EN**
- **Repository**: [thoxuong92/com.se7en.applovin](https://github.com/thoxuong92/com.se7en.applovin.git)
