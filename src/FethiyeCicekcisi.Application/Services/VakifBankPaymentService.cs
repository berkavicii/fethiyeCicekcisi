using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FethiyeCicekcisi.Application.Services;

/// <summary>
/// VakıfBank Sanal POS bilgileri. Gerçek değerler appsettings.json'a YAZILMAZ — sunucuda
/// ortam değişkeniyle verilir: VakifBank__MerchantId, VakifBank__TerminalNo, VakifBank__Password,
/// VakifBank__UseTestEnvironment.
/// </summary>
public class VakifBankSettings
{
    public string MerchantId { get; set; } = string.Empty;
    public string TerminalNo { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>true: bankanın herkese açık test ortamı (test kartlarıyla, para çekilmez).
    /// Canlıda false olmalı.</summary>
    public bool UseTestEnvironment { get; set; } = true;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(MerchantId) &&
        !string.IsNullOrWhiteSpace(TerminalNo) &&
        !string.IsNullOrWhiteSpace(Password);

    // Adresler: "VakıfBank Standart API Entegrasyon Rehberi" v1.3 (VB-VPOS-API-DEV-002), bölüm 3.
    public string EnrollmentUrl => UseTestEnvironment
        ? "https://inbound.apigatewaytest.vakifbank.com.tr:8443/threeDGateway/Enrollment"
        : "https://inbound.apigateway.vakifbank.com.tr:8443/threeDGateway/Enrollment";

    public string ProvisionUrl => UseTestEnvironment
        ? "https://inbound.apigatewaytest.vakifbank.com.tr:8443/virtualPos/Vposreq"
        : "https://apigw.vakifbank.com.tr:8443/virtualPos/Vposreq";
}

public record EnrollmentResult(
    bool IsEnrolled,
    string? Status,
    string? AcsUrl,
    string? PaReq,
    string? Md,
    string? TermUrl,
    string? ErrorCode,
    string? ErrorMessage);

public record ProvisionResult(
    bool IsSuccess,
    string? ResultCode,
    string? ResultDetail,
    string? TransactionId,
    string? AuthCode,
    string? Rrn,
    decimal? Amount,
    string RawResponse);

/// <summary>
/// VakıfBank 3D Secure akışı (Standart API):
///   1) Enrollment: kart bankaya gönderilir, 3D doğrulama formu (PaReq/MD/ACSUrl) alınır.
///   2) Müşteri kendi bankasının doğrulama ekranına yönlendirilir; sonuç SuccessUrl/FailureUrl'e döner.
///   3) Provizyon "3DS metodu" ile alınır: kart numarası tekrar gönderilmez, banka
///      MpiTransactionId (= VerifyEnrollmentRequestId) üzerinden eşleştirir.
/// Kart numarası, CVV ve API şifresi hiçbir yere kaydedilmez ve loglanmaz.
/// </summary>
public class VakifBankPaymentService
{
    private readonly VakifBankSettings _settings;
    private readonly HttpClient _http;
    private readonly ILogger<VakifBankPaymentService> _logger;

    public VakifBankPaymentService(IConfiguration configuration, HttpClient http, ILogger<VakifBankPaymentService> logger)
    {
        _settings = configuration.GetSection("VakifBank").Get<VakifBankSettings>() ?? new VakifBankSettings();
        _http = http;
        _http.Timeout = TimeSpan.FromSeconds(60);
        _logger = logger;
    }

    public bool IsConfigured => _settings.IsConfigured;
    public bool IsTestEnvironment => _settings.UseTestEnvironment;

    public static string FormatAmount(decimal amount) =>
        amount.ToString("0.00", CultureInfo.InvariantCulture);

    public async Task<EnrollmentResult> EnrollAsync(
        string pan, int expiryMonth, int expiryYear, decimal amount,
        string verifyEnrollmentRequestId, string successUrl, string failureUrl, string language)
    {
        var form = new Dictionary<string, string>
        {
            ["Pan"] = pan,
            ["ExpiryDate"] = $"{expiryYear % 100:00}{expiryMonth:00}", // YYAA
            ["PurchaseAmount"] = FormatAmount(amount),
            ["Currency"] = "949",
            ["VerifyEnrollmentRequestId"] = verifyEnrollmentRequestId,
            ["MerchantId"] = _settings.MerchantId,
            ["MerchantPassword"] = _settings.Password,
            ["SuccessUrl"] = successUrl,
            ["FailureUrl"] = failureUrl,
            ["Language"] = language
        };

        string body;
        try
        {
            using var response = await _http.PostAsync(_settings.EnrollmentUrl, new FormUrlEncodedContent(form));
            body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                _logger.LogWarning("VakıfBank enrollment HTTP {Status} (istek {RequestId})",
                    (int)response.StatusCode, verifyEnrollmentRequestId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "VakıfBank enrollment isteği başarısız (istek {RequestId})", verifyEnrollmentRequestId);
            return new EnrollmentResult(false, null, null, null, null, null, "CONNECTION", "Bankaya bağlanılamadı.");
        }

        XElement? root;
        try { root = XDocument.Parse(body).Root; }
        catch
        {
            _logger.LogWarning("VakıfBank enrollment cevabı XML değil (istek {RequestId}, uzunluk {Len})",
                verifyEnrollmentRequestId, body.Length);
            return new EnrollmentResult(false, null, null, null, null, null, "PARSE", "Bankadan beklenmeyen cevap alındı.");
        }

        var status = Find(root, "Status");
        var errorCode = Find(root, "ErrorCode") ?? Find(root, "MessageErrorCode");
        var errorMessage = Find(root, "ErrorMessage");
        var result = new EnrollmentResult(
            IsEnrolled: status == "Y",
            Status: status,
            AcsUrl: Find(root, "ACSUrl"),
            PaReq: Find(root, "PaReq"),
            Md: Find(root, "MD"),
            TermUrl: Find(root, "TermUrl"),
            ErrorCode: errorCode,
            ErrorMessage: errorMessage);

        _logger.LogInformation("VakıfBank enrollment: istek {RequestId}, Status={Status}, Kod={Code}, Mesaj={Message}",
            verifyEnrollmentRequestId, status, errorCode, errorMessage);
        return result;
    }

    /// <summary>3DS metodlu satış provizyonu (rehber bölüm 6.2/6.3).</summary>
    public async Task<ProvisionResult> ProvisionAsync(
        string verifyEnrollmentRequestId, string eci, string cavv, string clientIp, string orderId)
    {
        var xml = new XElement("VposRequest",
            new XElement("TransactionType", "Sale"),
            new XElement("MerchantId", _settings.MerchantId),
            new XElement("TerminalNo", _settings.TerminalNo),
            new XElement("Password", _settings.Password),
            new XElement("ClientIp", clientIp),
            new XElement("CAVV", cavv),
            new XElement("ECI", eci),
            new XElement("MpiTransactionId", verifyEnrollmentRequestId),
            new XElement("OrderId", orderId),
            new XElement("TransactionDeviceSource", "0"));

        string body;
        try
        {
            var content = new StringContent(xml.ToString(SaveOptions.DisableFormatting), Encoding.UTF8);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/xml") { CharSet = "utf-8" };
            using var response = await _http.PostAsync(_settings.ProvisionUrl, content);
            body = await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "VakıfBank provizyon isteği başarısız (istek {RequestId})", verifyEnrollmentRequestId);
            return new ProvisionResult(false, "CONNECTION", "Bankaya bağlanılamadı.", null, null, null, null, string.Empty);
        }

        XElement? root;
        try { root = XDocument.Parse(body).Root; }
        catch
        {
            _logger.LogWarning("VakıfBank provizyon cevabı XML değil (istek {RequestId})", verifyEnrollmentRequestId);
            return new ProvisionResult(false, "PARSE", "Bankadan beklenmeyen cevap alındı.", null, null, null, null, string.Empty);
        }

        var code = Find(root, "ResultCode");
        decimal? amount = decimal.TryParse(Find(root, "CurrencyAmount") ?? Find(root, "TLAmount"),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var a) ? a : null;

        var result = new ProvisionResult(
            IsSuccess: code == "0000",
            ResultCode: code,
            ResultDetail: Find(root, "ResultDetail"),
            TransactionId: Find(root, "TransactionId"),
            AuthCode: Find(root, "AuthCode"),
            Rrn: Find(root, "Rrn"),
            Amount: amount,
            // Provizyon cevabında kart numarası/şifre yok (kart sahibi adı maskeli gelir) — kayıt için güvenli.
            RawResponse: body);

        _logger.LogInformation("VakıfBank provizyon: istek {RequestId}, Kod={Code}, Detay={Detail}, İşlem={TxId}",
            verifyEnrollmentRequestId, code, result.ResultDetail, result.TransactionId);
        return result;
    }

    /// <summary>
    /// Doğrulama dönüşündeki hash'i kontrol eder (Güvenli Ortak Ödeme rehberi bölüm 13):
    /// VerifyEnrollmentRequestId + MerchantId + CurrencyCode + Amount(kuruş) + ECI(2 hane) + CAVV +
    /// MdStatus + ParesStatus + Password → ISO-8859-9 → SHA-256 → Base64.
    /// </summary>
    public bool VerifyReturnHash(string hash, string verifyEnrollmentRequestId, decimal amount,
        string eci, string cavv, string mdStatus, string paresStatus)
    {
        var amountInKurus = ((long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);
        var data = verifyEnrollmentRequestId + _settings.MerchantId + "949" + amountInKurus +
                   eci.PadLeft(2, '0') + cavv + mdStatus + paresStatus + _settings.Password;

        byte[] digest;
        try
        {
            var encoding = Encoding.GetEncoding("ISO-8859-9");
            digest = SHA256.HashData(encoding.GetBytes(data));
        }
        catch (ArgumentException)
        {
            digest = SHA256.HashData(Encoding.Latin1.GetBytes(data));
        }

        var expected = Encoding.ASCII.GetBytes(Convert.ToBase64String(digest));
        var actual = Encoding.ASCII.GetBytes(hash);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string? Find(XElement? root, string name)
    {
        if (root is null) return null;
        var el = root.DescendantsAndSelf()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase));
        var value = el?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
