using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FethiyeCicekcisi.Application.Services;
using FethiyeCicekcisi.Core.Entities;
using FethiyeCicekcisi.Core.Enums;
using FethiyeCicekcisi.Core.Interfaces.Repositories;
using FethiyeCicekcisi.Web.ViewModels.Order;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace FethiyeCicekcisi.Web.Controllers;

[Route("siparis")]
public class OrderController : Controller
{
    private readonly OrderService _orderService;
    private readonly CartService _cartService;
    private readonly VakifBankPaymentService _vakifBank;
    private readonly IPaymentRepository _paymentRepo;
    private readonly IDeliveryZoneRepository _zoneRepo;
    private readonly IPromoCodeRepository _promoRepo;
    private readonly UserManager<AppUser> _userManager;
    private readonly IWebHostEnvironment _env;
    private readonly IConfiguration _config;
    private readonly ILogger<OrderController> _logger;
    private const string SessionIdKey = "cart_session_id";

    /// <summary>Bir sipariş için kart formundan en fazla bu kadar 3D Secure denemesi başlatılabilir.</summary>
    private const int MaxPaymentAttempts = 5;
    /// <summary>Bankadan dönüş adresindeki tek kullanımlık doğrulama değerinin ömrü.</summary>
    private static readonly TimeSpan ReturnTokenLifetime = TimeSpan.FromMinutes(20);

    /// <summary>Simüle ödeme ekranı YALNIZCA geliştirme ortamında ve VakıfBank bilgileri
    /// girilmemişken açılır — canlıda hiçbir koşulda devreye girmez.</summary>
    private bool UseSimulatedPayment => _env.IsDevelopment() && !_vakifBank.IsConfigured;

    /// <summary>"Gel Al" seçildiğinde alıcı adresi olarak kullanılan sabit mağaza adresi —
    /// bu seçenekte teslimat ücreti alınmaz.</summary>
    private const string PickupAddressLine1 = "Tuzla, İnönü Blv. 125/c";
    private const string PickupCity = "Muğla";
    private const string PickupDistrict = "Fethiye";
    private const string PickupZipCode = "48300";

    public OrderController(
        OrderService orderService,
        CartService cartService,
        VakifBankPaymentService vakifBank,
        IPaymentRepository paymentRepo,
        IDeliveryZoneRepository zoneRepo,
        IPromoCodeRepository promoRepo,
        UserManager<AppUser> userManager,
        IWebHostEnvironment env,
        IConfiguration config,
        ILogger<OrderController> logger)
    {
        _orderService = orderService;
        _cartService = cartService;
        _vakifBank = vakifBank;
        _paymentRepo = paymentRepo;
        _zoneRepo = zoneRepo;
        _promoRepo = promoRepo;
        _userManager = userManager;
        _env = env;
        _config = config;
        _logger = logger;
    }

    /// <summary>Siparişi bu ziyaretçi mi verdi: üyeli siparişte aynı kullanıcı, misafir
    /// siparişinde aynı sepet oturumu.</summary>
    private bool IsOrderOwner(Order order)
    {
        var userId = GetUserId();
        if (order.UserId != null)
            return userId != null && order.UserId == userId;
        var sessionId = GetSessionId();
        return !string.IsNullOrEmpty(order.GuestSessionId) && order.GuestSessionId == sessionId;
    }

    private string GetClientIp()
    {
        var ip = HttpContext.Connection.RemoteIpAddress;
        if (ip is null) return "127.0.0.1";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        var s = ip.ToString();
        return s == "::1" ? "127.0.0.1" : s;
    }

    /// <summary>
    /// Bankanın dönüş adresi için kök adres. Banka "localhost"/IP içeren adresleri reddeder ve
    /// Nginx arkasında Request.Host güvenilir olmayabilir; bu yüzden canlıda sitenin bilinen
    /// adresi (SiteSettings:SiteUrl) kullanılır. VakifBank:ReturnBaseUrl ile ezilebilir
    /// (yerel testte bankanın kabul ettiği bir alan adı vermek için).
    /// </summary>
    private string BuildReturnBaseUrl()
    {
        var configured = _config["VakifBank:ReturnBaseUrl"];
        if (string.IsNullOrWhiteSpace(configured) && !_env.IsDevelopment())
            configured = _config["SiteSettings:SiteUrl"];
        if (string.IsNullOrWhiteSpace(configured))
            configured = $"{Request.Scheme}://{Request.Host}";
        return configured.TrimEnd('/');
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private string? GetUserId() => User.Identity?.IsAuthenticated == true
        ? _userManager.GetUserId(User)
        : null;

    private string GetSessionId() => HttpContext.Session.GetString(SessionIdKey) ?? string.Empty;

    /// <summary>Sepetteki TÜM ürünler aynı gün teslimata uygunsa bugün, aksi hâlde en
    /// erken yarın teslim edilebilir.</summary>
    private static DateOnly ComputeMinDeliveryDate(IReadOnlyCollection<CartItem> items)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var allSameDay = items.All(i => i.Product?.IsSameDayDelivery == true);
        return allSameDay ? today : today.AddDays(1);
    }

    /// <summary>Promosyon kodunun ara toplam üzerinden indirimi (kod geçersizse 0).</summary>
    private static decimal ComputeDiscount(PromoCode? promo, decimal subTotal) => promo switch
    {
        null => 0,
        { DiscountType: PromoDiscountType.Percent } => Math.Round(subTotal * promo.Amount / 100m, 2),
        _ => Math.Min(promo.Amount, subTotal)
    };

    // Üyeliksiz sipariş: [Authorize] yok — misafir sepeti oturum kimliğiyle taşınır.
    [HttpGet("odeme")]
    public async Task<IActionResult> Checkout()
    {
        var userId = GetUserId();
        var sessionId = GetSessionId();
        var items = (await _cartService.GetCartItemsAsync(userId, sessionId)).ToList();

        if (!items.Any())
            return RedirectToAction("Index", "Cart");

        var subTotal = items.Sum(i => i.TotalPrice);
        var minDate = ComputeMinDeliveryDate(items);

        var vm = new CheckoutViewModel
        {
            CartItems = items,
            SubTotal = subTotal,
            ShippingCost = 0,
            TotalAmount = subTotal,
            MinDeliveryDate = minDate,
            DeliveryDate = minDate,
            AnyItemAllowsMessageCard = items.Any(i => i.Product?.AllowsMessageCard == true),
            Zones = await _zoneRepo.GetActiveAsync()
        };

        if (userId != null)
        {
            var user = await _userManager.FindByIdAsync(userId);
            if (user != null)
            {
                vm.SenderName = user.FullName.Trim();
                vm.SenderEmail = user.Email ?? string.Empty;
                vm.SenderPhone = user.PhoneNumber ?? string.Empty;
            }
        }

        return View(vm);
    }

    [HttpPost("odeme")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Checkout(CheckoutViewModel model)
    {
        var userId = GetUserId();
        var sessionId = GetSessionId();
        var items = (await _cartService.GetCartItemsAsync(userId, sessionId)).ToList();

        if (!items.Any())
            return RedirectToAction("Index", "Cart");

        // Online ödeme bilgileri sunucuda tanımlı değilse sipariş hiç oluşturulmaz.
        if (!_vakifBank.IsConfigured && !UseSimulatedPayment)
        {
            _logger.LogError("VakıfBank Sanal POS bilgileri tanımlı değil; online ödeme kapalı.");
            TempData["Error"] = "Online ödeme şu anda kullanılamıyor. Siparişinizi WhatsApp'tan (0532 631 9020) verebilirsiniz.";
            return RedirectToAction("Checkout");
        }

        var subTotal = items.Sum(i => i.TotalPrice);
        var minDate = ComputeMinDeliveryDate(items);
        var anyCardAllowed = items.Any(i => i.Product?.AllowsMessageCard == true);

        // Tarih alt sınırı sunucuda da doğrulanır — input'un min attribute'u aşılabilir.
        if (model.DeliveryDate.HasValue && model.DeliveryDate.Value < minDate)
            ModelState.AddModelError(nameof(model.DeliveryDate),
                $"Bu sepet için en erken teslimat tarihi {minDate:dd.MM.yyyy}.");

        if (!anyCardAllowed && !string.IsNullOrWhiteSpace(model.CardMessage))
            ModelState.AddModelError(nameof(model.CardMessage),
                "Sepetinizdeki ürünler not kartı kabul etmiyor.");

        DeliveryZone? zone = null;
        if (model.DeliveryType == DeliveryType.GelAl)
        {
            // Mağazadan gel-al: bölge/adres seçilmez, ücret alınmaz.
            ModelState.Remove(nameof(model.DeliveryZoneId));
            ModelState.Remove(nameof(model.RecipientAddressLine1));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(model.RecipientAddressLine1))
                ModelState.AddModelError(nameof(model.RecipientAddressLine1), "Teslimat adresi zorunludur.");

            if (!model.DeliveryZoneId.HasValue)
            {
                ModelState.AddModelError(nameof(model.DeliveryZoneId), "Teslimat bölgesi seçiniz.");
            }
            else
            {
                zone = await _zoneRepo.GetByIdAsync(model.DeliveryZoneId.Value);
                if (zone is null || !zone.IsActive || zone.IsDeleted)
                    ModelState.AddModelError(nameof(model.DeliveryZoneId), "Geçerli bir teslimat bölgesi seçiniz.");
            }
        }

        PromoCode? promo = null;
        if (!string.IsNullOrWhiteSpace(model.PromoCode))
        {
            promo = await _promoRepo.GetByCodeAsync(model.PromoCode);
            if (promo is null)
                ModelState.AddModelError(nameof(model.PromoCode), "Promosyon kodu geçersiz.");
        }

        if (!ModelState.IsValid)
        {
            model.CartItems = items;
            model.SubTotal = subTotal;
            model.ShippingCost = zone?.Fee ?? 0;
            model.TotalAmount = subTotal + model.ShippingCost - ComputeDiscount(promo, subTotal);
            model.MinDeliveryDate = minDate;
            model.AnyItemAllowsMessageCard = anyCardAllowed;
            model.Zones = await _zoneRepo.GetActiveAsync();
            return View(model);
        }

        var isPickup = model.DeliveryType == DeliveryType.GelAl;

        var recipientAddress = isPickup
            ? new Address
            {
                FirstName = model.RecipientFirstName,
                LastName = model.RecipientLastName,
                Phone = model.RecipientPhone,
                AddressLine1 = PickupAddressLine1,
                AddressLine2 = null,
                City = PickupCity,
                District = PickupDistrict,
                ZipCode = PickupZipCode
            }
            : new Address
            {
                FirstName = model.RecipientFirstName,
                LastName = model.RecipientLastName,
                Phone = model.RecipientPhone,
                AddressLine1 = model.RecipientAddressLine1,
                AddressLine2 = model.RecipientAddressLine2,
                City = zone!.City,
                District = zone.Name
            };

        var details = new CheckoutDetails(
            model.SenderName,
            model.SenderPhone,
            model.SenderEmail,
            model.IsAnonymousSender,
            model.DeliveryDate!.Value,
            model.DeliveryTimeSlot,
            anyCardAllowed ? model.CardMessage : null,
            model.Notes,
            DeliveryType: model.DeliveryType,
            ZoneFee: isPickup ? 0 : zone!.Fee,
            Discount: ComputeDiscount(promo, subTotal),
            PromoCode: promo?.Code,
            GuestSessionId: sessionId);

        Order order;
        try
        {
            order = await _orderService.CreateOrderFromCartAsync(userId, sessionId, recipientAddress, details);
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
            return RedirectToAction("Index", "Cart");
        }

        // Sipariş ödeme kaydı (Order ile bire bir). PayTRMerchantOid alanı tarihsel adıyla
        // sipariş numarasını tutar; ödeme sonucu bu numarayla işlenir.
        var payment = new Payment
        {
            OrderId = order.Id,
            PayTRMerchantOid = order.OrderNumber,
            Amount = order.TotalAmount,
            CreatedAt = DateTime.UtcNow
        };
        await _paymentRepo.AddAsync(payment);
        await _paymentRepo.SaveChangesAsync();

        if (UseSimulatedPayment)
            return View("SimulatedPayment", new OrderSummaryViewModel { Order = order });

        return RedirectToAction(nameof(CardPayment), new { orderNumber = order.OrderNumber });
    }

    /// <summary>Ödeme sayfasında promosyon kodunu anında doğrulayıp indirimi döndürür —
    /// asıl hesap her zaman sunucuda POST sırasında yeniden yapılır.</summary>
    [HttpGet("promo-kontrol")]
    public async Task<IActionResult> CheckPromo(string? kod)
    {
        if (string.IsNullOrWhiteSpace(kod))
            return Json(new { valid = false, message = "Kod giriniz." });

        var userId = GetUserId();
        var items = await _cartService.GetCartItemsAsync(userId, GetSessionId());
        var subTotal = items.Sum(i => i.TotalPrice);

        var promo = await _promoRepo.GetByCodeAsync(kod);
        if (promo is null)
            return Json(new { valid = false, message = "Promosyon kodu geçersiz." });

        var discount = ComputeDiscount(promo, subTotal);
        return Json(new { valid = true, discount, message = $"Kod uygulandı: −{discount:N2} ₺" });
    }

    // ------------------------------------------------------------------------------------
    // VakıfBank 3D Secure ödeme
    //   1) GET/POST kart/{no}: kart formu → bankada 3D doğrulama başlatılır (Enrollment)
    //   2) Tarayıcı kartı çıkaran bankanın SMS doğrulama ekranına otomatik yönlendirilir
    //   3) Banka tarayıcıyı 3d-donus?t=... adresine POST eder → kontroller → provizyon
    // Kart numarası hiçbir yere kaydedilmez/loglanmaz; provizyon "3DS metodu" ile kart
    // numarası tekrar gönderilmeden MpiTransactionId üzerinden alınır.
    // ------------------------------------------------------------------------------------

    [HttpGet("kart/{orderNumber}")]
    public async Task<IActionResult> CardPayment(string orderNumber)
    {
        var order = await _orderService.GetOrderByNumberAsync(orderNumber);
        if (order is null || !IsOrderOwner(order)) return NotFound();

        var redirect = RedirectIfNotPayable(order);
        if (redirect != null) return redirect;

        return View(new CardPaymentViewModel { Order = order, IsTestEnvironment = _vakifBank.IsTestEnvironment });
    }

    [HttpPost("kart/{orderNumber}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CardPayment(string orderNumber, CardPaymentViewModel model)
    {
        var order = await _orderService.GetOrderByNumberAsync(orderNumber);
        if (order is null || !IsOrderOwner(order)) return NotFound();

        var redirect = RedirectIfNotPayable(order);
        if (redirect != null) return redirect;

        if (!_vakifBank.IsConfigured) return NotFound();

        var payment = await _paymentRepo.GetByOrderIdAsync(order.Id);
        if (payment is null)
        {
            payment = new Payment
            {
                OrderId = order.Id,
                PayTRMerchantOid = order.OrderNumber,
                Amount = order.TotalAmount,
                CreatedAt = DateTime.UtcNow
            };
            await _paymentRepo.AddAsync(payment);
            await _paymentRepo.SaveChangesAsync();
        }
        if (payment.Status != PaymentStatus.Pending)
            return RedirectToAction(payment.Status == PaymentStatus.Success ? "Success" : "Fail", new { siparis = order.OrderNumber });

        IActionResult FormWithError(string message)
        {
            // Kart numarası forma geri basılmaz.
            return View(new CardPaymentViewModel
            {
                Order = order,
                IsTestEnvironment = _vakifBank.IsTestEnvironment,
                CardHolderName = model.CardHolderName,
                ExpiryMonth = model.ExpiryMonth,
                ExpiryYear = model.ExpiryYear,
                ErrorMessage = message
            });
        }

        if (payment.AttemptCount >= MaxPaymentAttempts)
        {
            await _orderService.HandlePaymentCallbackAsync(order.OrderNumber, false, null,
                "Çok fazla başarısız ödeme denemesi.", null);
            TempData["PaymentError"] = "Bu sipariş için çok fazla ödeme denemesi yapıldı. Lütfen sepetinizden yeniden sipariş oluşturun.";
            return RedirectToAction("Fail", new { siparis = order.OrderNumber });
        }

        var pan = new string((model.CardNumber ?? string.Empty).Where(char.IsDigit).ToArray());
        var year = model.ExpiryYear < 100 ? 2000 + model.ExpiryYear : model.ExpiryYear;
        if (pan.Length is < 15 or > 19 || !PassesLuhn(pan))
            return FormWithError("Kart numarası geçersiz. Lütfen kontrol edin.");
        if (model.ExpiryMonth is < 1 or > 12 || year < 2000)
            return FormWithError("Son kullanma tarihi geçersiz.");
        var now = DateTime.UtcNow.AddHours(3);
        if (year < now.Year || (year == now.Year && model.ExpiryMonth < now.Month))
            return FormWithError("Kartınızın son kullanma tarihi geçmiş.");

        var enrollmentId = Guid.NewGuid().ToString("N");
        var token = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

        payment.AttemptCount++;
        payment.EnrollmentRequestId = enrollmentId;
        payment.ReturnTokenHash = HashToken(token);
        payment.ReturnTokenExpiresAt = DateTime.UtcNow.Add(ReturnTokenLifetime);
        payment.UpdatedAt = DateTime.UtcNow;
        _paymentRepo.Update(payment);
        await _paymentRepo.SaveChangesAsync();

        var returnUrl = BuildReturnBaseUrl() + Url.Action(nameof(ThreeDReturn), "Order", new { t = token })!;
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? "tr-TR" : "en-US";

        var enrollment = await _vakifBank.EnrollAsync(pan, model.ExpiryMonth, year, order.TotalAmount,
            enrollmentId, returnUrl, returnUrl, language);

        if (!enrollment.IsEnrolled || string.IsNullOrEmpty(enrollment.PaReq) ||
            !Uri.TryCreate(enrollment.AcsUrl, UriKind.Absolute, out var acsUri) || acsUri.Scheme != Uri.UriSchemeHttps)
        {
            payment.ReturnTokenHash = null;
            payment.ReturnTokenExpiresAt = null;
            _paymentRepo.Update(payment);
            await _paymentRepo.SaveChangesAsync();

            return FormWithError(enrollment.Status == "N"
                ? "Kartınız 3D Secure (SMS ile doğrulama) sistemine kayıtlı değil. Lütfen başka bir kart deneyin veya bankanızla görüşün."
                : $"Kart doğrulaması başlatılamadı{(string.IsNullOrEmpty(enrollment.ErrorCode) ? "" : $" (kod {enrollment.ErrorCode})")}. Bilgileri kontrol edip tekrar deneyin.");
        }

        return View("ThreeDRedirect", new ThreeDRedirectViewModel
        {
            AcsUrl = enrollment.AcsUrl!,
            PaReq = enrollment.PaReq!,
            Md = enrollment.Md ?? string.Empty,
            TermUrl = enrollment.TermUrl
        });
    }

    /// <summary>Bankanın 3D doğrulama sonrası tarayıcıyı gönderdiği adres. Banka sitesinden
    /// gelen POST olduğu için antiforgery ve oturum çerezi beklenmez; eşleştirme URL'deki tek
    /// kullanımlık değerle yapılır, sonuç ise bankaya sunucudan provizyon isteğiyle kesinleşir.</summary>
    [AcceptVerbs("GET", "POST", Route = "3d-donus")]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> ThreeDReturn([FromQuery] string? t)
    {
        if (string.IsNullOrEmpty(t)) return RedirectToAction("Fail");

        var payment = await _paymentRepo.GetByReturnTokenHashAsync(HashToken(t));
        if (payment is null)
        {
            _logger.LogWarning("3D dönüşü: geçersiz veya kullanılmış doğrulama değeri.");
            return RedirectToAction("Fail");
        }

        var orderNumber = payment.Order.OrderNumber;
        var expired = payment.ReturnTokenExpiresAt is null || payment.ReturnTokenExpiresAt < DateTime.UtcNow;

        // Tek kullanımlık: ilk dönüşte hemen geçersiz kılınır.
        payment.ReturnTokenHash = null;
        payment.ReturnTokenExpiresAt = null;
        payment.UpdatedAt = DateTime.UtcNow;
        _paymentRepo.Update(payment);
        await _paymentRepo.SaveChangesAsync();

        if (payment.Status != PaymentStatus.Pending)
            return RedirectToAction(payment.Status == PaymentStatus.Success ? "Success" : "Fail", new { siparis = orderNumber });

        var form = Request.HasFormContentType ? Request.Form : null;
        string F(string name)
        {
            if (form != null)
                foreach (var kv in form)
                    if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                        return kv.Value.ToString().Trim();
            foreach (var kv in Request.Query)
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                    return kv.Value.ToString().Trim();
            return string.Empty;
        }

        var status = F("Status");
        var eci = F("Eci");
        if (eci.Length == 1) eci = "0" + eci;
        var cavv = F("Cavv");
        var mdStatus = F("MdStatus");
        var paresStatus = F("ParesStatus");
        var requestId = F("VerifyEnrollmentRequestId");
        var hash = F("Hash");
        var errorCode = F("ErrorCode");
        var errorMessage = F("ErrorMessage");

        // Yalnızca hassas olmayan alanlar loglanır (kart numarası, CAVV, hash loglanmaz).
        _logger.LogInformation(
            "3D dönüşü: sipariş {Order}, alanlar [{Keys}], Status={Status}, Eci={Eci}, MdStatus={MdStatus}, Hata={Code} {Message}",
            orderNumber, form is null ? "" : string.Join(",", form.Keys), status, eci, mdStatus, errorCode, errorMessage);

        async Task<IActionResult> Fail(string reason, string customerMessage)
        {
            await _orderService.HandlePaymentCallbackAsync(orderNumber, false, null, reason,
                $"3D: Status={status}; Eci={eci}; MdStatus={mdStatus}; ErrorCode={errorCode}; ErrorMessage={errorMessage}");
            TempData["PaymentError"] = customerMessage;
            return RedirectToAction("Fail", new { siparis = orderNumber });
        }

        if (expired)
            return await Fail("3D doğrulama süresi doldu.", "Ödeme doğrulamasının süresi doldu. Lütfen tekrar deneyin.");
        // Dönüş zaten tek kullanımlık değerle bu ödemeye bağlı; banka kimliği göndermediyse
        // kayıtlı olan kullanılır, gönderdiyse eşleşmesi şarttır.
        if (string.IsNullOrEmpty(requestId)) requestId = payment.EnrollmentRequestId ?? string.Empty;
        if (string.IsNullOrEmpty(requestId) || !string.Equals(requestId, payment.EnrollmentRequestId, StringComparison.Ordinal))
            return await Fail("3D dönüşündeki işlem kimliği eşleşmedi.", "Ödeme doğrulanamadı. Lütfen tekrar deneyin.");
        if (status != "Y")
            return await Fail($"3D doğrulama başarısız (Status={status}, {errorCode} {errorMessage}).",
                "Kartınızın 3D Secure (SMS) doğrulaması tamamlanamadı. Lütfen tekrar deneyin.");
        if (eci is not ("02" or "05") || string.IsNullOrEmpty(cavv) || (mdStatus.Length > 0 && mdStatus != "1"))
            return await Fail($"3D doğrulama tam güvenli değil (Eci={eci}, MdStatus={mdStatus}).",
                "Kartınızın 3D Secure doğrulaması tamamlanamadı. Lütfen başka bir kart deneyin.");
        // Hash, rehberde Ortak Ödeme için tarif edilmiş; 3D dönüşünde formül farklıysa tüm ödemeleri
        // reddetmemek için yalnızca uyarı loglanır. Asıl güvence provizyondur: banka işlemi
        // MpiTransactionId + CAVV üzerinden sunucudan sunucuya doğrular, sahte dönüş para çekemez.
        if (hash.Length > 0 && !_vakifBank.VerifyReturnHash(hash, requestId, payment.Amount, eci, cavv, mdStatus, paresStatus))
            _logger.LogWarning("3D dönüşü: hash doğrulanamadı (sipariş {Order}); provizyonla doğrulamaya devam ediliyor.", orderNumber);

        var provision = await _vakifBank.ProvisionAsync(requestId, eci, cavv, GetClientIp(), orderNumber);
        if (!provision.IsSuccess)
        {
            await _orderService.HandlePaymentCallbackAsync(orderNumber, false, provision.TransactionId,
                $"Provizyon reddedildi: {provision.ResultCode} {provision.ResultDetail}", provision.RawResponse);
            TempData["PaymentError"] = string.IsNullOrEmpty(provision.ResultDetail)
                ? "Ödemeniz bankanız tarafından onaylanmadı."
                : $"Ödemeniz onaylanmadı: {provision.ResultDetail}";
            return RedirectToAction("Fail", new { siparis = orderNumber });
        }

        if (provision.Amount is decimal charged && charged != payment.Amount)
        {
            // Olmaması gereken durum: para çekildi ama tutar sipariş tutarından farklı.
            _logger.LogError("Provizyon tutarı uyuşmuyor: sipariş {Order}, beklenen {Expected}, çekilen {Charged}, işlem {TxId}",
                orderNumber, payment.Amount, charged, provision.TransactionId);
            await _orderService.HandlePaymentCallbackAsync(orderNumber, false, provision.TransactionId,
                $"TUTAR UYUŞMAZLIĞI: beklenen {payment.Amount}, çekilen {charged}. Banka panelinden kontrol edip iade edin.",
                provision.RawResponse);
            TempData["PaymentError"] = "Ödemenizde bir uyuşmazlık oluştu. Lütfen bizimle WhatsApp'tan (0532 631 9020) iletişime geçin.";
            return RedirectToAction("Fail", new { siparis = orderNumber });
        }

        await _orderService.HandlePaymentCallbackAsync(orderNumber, true, provision.TransactionId, null, provision.RawResponse);
        return RedirectToAction("Success", new { siparis = orderNumber });
    }

    /// <summary>Sipariş artık ödenebilir değilse (ödendi/başarısız) ilgili sayfaya yönlendirir.</summary>
    private IActionResult? RedirectIfNotPayable(Order order) => order.Status switch
    {
        OrderStatus.Pending or OrderStatus.PaymentPending => null,
        OrderStatus.PaymentFailed or OrderStatus.Cancelled or OrderStatus.Refunded =>RedirectToAction("Fail", new { siparis = order.OrderNumber }),
        _ => RedirectToAction("Success", new { siparis = order.OrderNumber })
    };

    private static bool PassesLuhn(string digits)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
            doubleIt = !doubleIt;
        }
        return sum % 10 == 0;
    }

    /// <summary>Yalnızca geliştirme ortamında, banka bilgileri girilmemişken kullanılan
    /// simüle ödeme. Canlıda (Production) her zaman 404 döner.</summary>
    [HttpPost("test-odeme-sonucu")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SimulatePaymentResult(string orderNumber, bool approve)
    {
        if (!UseSimulatedPayment)
            return NotFound();

        var order = await _orderService.GetOrderByNumberAsync(orderNumber);
        if (order is null || !IsOrderOwner(order)) return NotFound();

        await _orderService.HandlePaymentCallbackAsync(
            orderNumber,
            approve,
            approve ? $"TEST-{Guid.NewGuid():N}".Substring(0, 20) : null,
            approve ? null : "Test modu: ödeme reddedildi (simülasyon)",
            "Simüle edilmiş yerel test ödemesi, bankaya istek gönderilmedi.");

        return approve
            ? RedirectToAction("Success", new { siparis = orderNumber })
            : RedirectToAction("Fail", new { siparis = orderNumber });
    }

    [HttpGet("basarili")]
    public async Task<IActionResult> Success([FromQuery] string? siparis = null)
    {
        if (siparis is null) return RedirectToAction("Index", "Home");
        var order = await _orderService.GetOrderByNumberAsync(siparis);
        if (order is null) return NotFound();
        return View(order);
    }

    [HttpGet("basarisiz")]
    public IActionResult Fail([FromQuery] string? siparis = null)
    {
        ViewBag.OrderNumber = siparis;
        return View();
    }

    [HttpGet("siparislerim")]
    [Authorize]
    public async Task<IActionResult> MyOrders()
    {
        var userId = GetUserId()!;
        var orders = await _orderService.GetUserOrdersAsync(userId);
        return View(orders);
    }

    [HttpGet("detay/{orderNumber}")]
    [Authorize]
    public async Task<IActionResult> Detail(string orderNumber)
    {
        var order = await _orderService.GetOrderByNumberAsync(orderNumber);
        if (order is null) return NotFound();

        var userId = GetUserId();
        if (order.UserId != userId && !User.IsInRole("Admin"))
            return Forbid();

        return View(order);
    }
}
