using FethiyeCicekcisi.Core.Enums;

namespace FethiyeCicekcisi.Core.Entities;

public class Payment : BaseEntity
{
    public int OrderId { get; set; }
    public Order Order { get; set; } = null!;
    public string? PayTRMerchantOid { get; set; }
    public string? PayTRToken { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public decimal Amount { get; set; }
    public string? PaymentMethod { get; set; }
    public string? TransactionId { get; set; }
    public string? FailReason { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? RawResponse { get; set; }

    // VakıfBank 3D Secure: son denemenin VerifyEnrollmentRequestId'si (provizyonda MpiTransactionId olur).
    public string? EnrollmentRequestId { get; set; }
    // Bankadan dönüş adresine eklenen tek kullanımlık doğrulama değerinin SHA-256 özeti
    // (değerin kendisi saklanmaz) ve son geçerlilik zamanı.
    public string? ReturnTokenHash { get; set; }
    public DateTime? ReturnTokenExpiresAt { get; set; }
    // Kart formuyla yapılan ödeme denemesi sayısı (kötüye kullanıma karşı sınırlanır).
    public int AttemptCount { get; set; }
}
