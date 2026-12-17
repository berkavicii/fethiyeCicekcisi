using FethiyeCicekcisi.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FethiyeCicekcisi.Infrastructure.Data.Configurations;

public class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Name).IsRequired().HasMaxLength(100);
        builder.Property(c => c.Slug).IsRequired().HasMaxLength(120);
        builder.HasIndex(c => c.Slug).IsUnique();
        builder.Property(c => c.Description).HasMaxLength(500);
        builder.Property(c => c.ImageUrl).HasMaxLength(500);

        builder.HasOne(c => c.Parent)
            .WithMany(c => c.Children)
            .HasForeignKey(c => c.ParentId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public class CategoryTranslationConfiguration : IEntityTypeConfiguration<CategoryTranslation>
{
    public void Configure(EntityTypeBuilder<CategoryTranslation> builder)
    {
        builder.HasKey(ct => ct.Id);
        builder.Property(ct => ct.LanguageCode).IsRequired().HasMaxLength(5);
        builder.Property(ct => ct.Name).IsRequired().HasMaxLength(100);
        builder.HasIndex(ct => new { ct.CategoryId, ct.LanguageCode }).IsUnique();

        builder.HasOne(ct => ct.Category)
            .WithMany(c => c.Translations)
            .HasForeignKey(ct => ct.CategoryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class OccasionConfiguration : IEntityTypeConfiguration<Occasion>
{
    public void Configure(EntityTypeBuilder<Occasion> builder)
    {
        builder.HasKey(o => o.Id);
        builder.Property(o => o.Name).IsRequired().HasMaxLength(100);
        builder.Property(o => o.Slug).IsRequired().HasMaxLength(120);
        builder.HasIndex(o => o.Slug).IsUnique();
    }
}

public class ProductOccasionConfiguration : IEntityTypeConfiguration<ProductOccasion>
{
    public void Configure(EntityTypeBuilder<ProductOccasion> builder)
    {
        builder.HasKey(po => new { po.ProductId, po.OccasionId });

        builder.HasOne(po => po.Product)
            .WithMany(p => p.ProductOccasions)
            .HasForeignKey(po => po.ProductId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(po => po.Occasion)
            .WithMany(o => o.ProductOccasions)
            .HasForeignKey(po => po.OccasionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class DeliveryZoneConfiguration : IEntityTypeConfiguration<DeliveryZone>
{
    public void Configure(EntityTypeBuilder<DeliveryZone> builder)
    {
        builder.HasKey(z => z.Id);
        builder.Property(z => z.City).IsRequired().HasMaxLength(100);
        builder.Property(z => z.Name).IsRequired().HasMaxLength(150);
        builder.Property(z => z.Fee).HasPrecision(18, 2);
    }
}

public class PromoCodeConfiguration : IEntityTypeConfiguration<PromoCode>
{
    public void Configure(EntityTypeBuilder<PromoCode> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Code).IsRequired().HasMaxLength(30);
        builder.HasIndex(p => p.Code).IsUnique();
        builder.Property(p => p.Amount).HasPrecision(18, 2);
    }
}

public class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Name).IsRequired().HasMaxLength(200);
        builder.Property(p => p.Code).HasMaxLength(30);
        builder.Property(p => p.Slug).IsRequired().HasMaxLength(220);
        builder.HasIndex(p => p.Slug).IsUnique();
        builder.Property(p => p.Price).HasPrecision(18, 2);
        builder.Property(p => p.DiscountPrice).HasPrecision(18, 2);
        builder.Property(p => p.Description).HasColumnType("text");
        builder.Property(p => p.ShortDescription).HasMaxLength(500);
        builder.Property(p => p.MainImageUrl).HasMaxLength(500);
        builder.Property(p => p.CareInstructions).HasMaxLength(500);

        builder.HasOne(p => p.Category)
            .WithMany(c => c.Products)
            .HasForeignKey(p => p.CategoryId)
            .OnDelete(DeleteBehavior.Restrict);

        // Soft-deleted ürünler (IsDeleted=true) hiçbir sorguda görünmesin — admin listesi dahil.
        // Gerçekten kalıcı silinemeyen (sipariş geçmişi olan) ürünler bu sayede admin ekranından
        // kaybolur; DB'de sadece sipariş bütünlüğü için satırı tutulur.
        builder.HasQueryFilter(p => !p.IsDeleted);
    }
}

public class ProductImageConfiguration : IEntityTypeConfiguration<ProductImage>
{
    public void Configure(EntityTypeBuilder<ProductImage> builder)
    {
        builder.HasKey(pi => pi.Id);
        builder.Property(pi => pi.ImageUrl).IsRequired().HasMaxLength(500);
        builder.Property(pi => pi.AltText).HasMaxLength(200);

        builder.HasOne(pi => pi.Product)
            .WithMany(p => p.Images)
            .HasForeignKey(pi => pi.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class ProductVariantConfiguration : IEntityTypeConfiguration<ProductVariant>
{
    public void Configure(EntityTypeBuilder<ProductVariant> builder)
    {
        builder.HasKey(pv => pv.Id);
        builder.Property(pv => pv.Size).HasMaxLength(50);
        builder.Property(pv => pv.SKU).HasMaxLength(50);
        builder.Property(pv => pv.PriceDifference).HasPrecision(18, 2);

        builder.HasOne(pv => pv.Product)
            .WithMany(p => p.Variants)
            .HasForeignKey(pv => pv.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class ProductTranslationConfiguration : IEntityTypeConfiguration<ProductTranslation>
{
    public void Configure(EntityTypeBuilder<ProductTranslation> builder)
    {
        builder.HasKey(pt => pt.Id);
        builder.Property(pt => pt.LanguageCode).IsRequired().HasMaxLength(5);
        builder.Property(pt => pt.Name).IsRequired().HasMaxLength(200);
        builder.HasIndex(pt => new { pt.ProductId, pt.LanguageCode }).IsUnique();

        builder.HasOne(pt => pt.Product)
            .WithMany(p => p.Translations)
            .HasForeignKey(pt => pt.ProductId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CartItemConfiguration : IEntityTypeConfiguration<CartItem>
{
    public void Configure(EntityTypeBuilder<CartItem> builder)
    {
        builder.HasKey(ci => ci.Id);
        builder.Property(ci => ci.UnitPrice).HasPrecision(18, 2);
        builder.Property(ci => ci.SessionId).HasMaxLength(100);

        builder.HasOne(ci => ci.User)
            .WithMany(u => u.CartItems)
            .HasForeignKey(ci => ci.UserId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired(false);

        builder.HasOne(ci => ci.Product)
            .WithMany(p => p.CartItems)
            .HasForeignKey(ci => ci.ProductId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(ci => ci.ProductVariant)
            .WithMany(pv => pv.CartItems)
            .HasForeignKey(ci => ci.ProductVariantId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);
    }
}

public class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.HasKey(o => o.Id);
        builder.Property(o => o.OrderNumber).IsRequired().HasMaxLength(30);
        builder.HasIndex(o => o.OrderNumber).IsUnique();
        builder.Property(o => o.SubTotal).HasPrecision(18, 2);
        builder.Property(o => o.ShippingCost).HasPrecision(18, 2);
        builder.Property(o => o.Discount).HasPrecision(18, 2);
        builder.Property(o => o.TotalAmount).HasPrecision(18, 2);
        builder.Property(o => o.SenderName).IsRequired().HasMaxLength(200);
        builder.Property(o => o.SenderPhone).IsRequired().HasMaxLength(20);
        builder.Property(o => o.SenderEmail).IsRequired().HasMaxLength(200);
        builder.Property(o => o.RecipientFirstName).IsRequired().HasMaxLength(100);
        builder.Property(o => o.RecipientLastName).IsRequired().HasMaxLength(100);
        builder.Property(o => o.RecipientPhone).IsRequired().HasMaxLength(20);
        builder.Property(o => o.RecipientAddressLine1).IsRequired().HasMaxLength(300);
        builder.Property(o => o.RecipientAddressLine2).HasMaxLength(300);
        builder.Property(o => o.RecipientCity).IsRequired().HasMaxLength(100);
        builder.Property(o => o.RecipientDistrict).IsRequired().HasMaxLength(100);
        builder.Property(o => o.RecipientZipCode).HasMaxLength(10);
        builder.Property(o => o.CardMessage).HasMaxLength(200);
        builder.Property(o => o.TrackingNumber).HasMaxLength(100);
        builder.Property(o => o.GuestSessionId).HasMaxLength(100);
        builder.Property(o => o.PromoCode).HasMaxLength(30);

        builder.HasOne(o => o.User)
            .WithMany(u => u.Orders)
            .HasForeignKey(o => o.UserId)
            .OnDelete(DeleteBehavior.SetNull)
            .IsRequired(false);
    }
}

public class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        builder.HasKey(oi => oi.Id);
        builder.Property(oi => oi.ProductName).IsRequired().HasMaxLength(200);
        builder.Property(oi => oi.VariantInfo).HasMaxLength(100);
        builder.Property(oi => oi.ProductImageUrl).HasMaxLength(500);
        builder.Property(oi => oi.UnitPrice).HasPrecision(18, 2);
        builder.Property(oi => oi.TotalPrice).HasPrecision(18, 2);

        builder.HasOne(oi => oi.Order)
            .WithMany(o => o.Items)
            .HasForeignKey(oi => oi.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Amount).HasPrecision(18, 2);
        builder.Property(p => p.PayTRMerchantOid).HasMaxLength(100);
        builder.Property(p => p.TransactionId).HasMaxLength(100);
        builder.Property(p => p.RawResponse).HasColumnType("text");
        builder.Property(p => p.EnrollmentRequestId).HasMaxLength(64);
        builder.Property(p => p.ReturnTokenHash).HasMaxLength(64);
        builder.HasIndex(p => p.ReturnTokenHash);

        builder.HasOne(p => p.Order)
            .WithOne(o => o.Payment)
            .HasForeignKey<Payment>(p => p.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class AddressConfiguration : IEntityTypeConfiguration<Address>
{
    public void Configure(EntityTypeBuilder<Address> builder)
    {
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Title).IsRequired().HasMaxLength(50);
        builder.Property(a => a.FirstName).IsRequired().HasMaxLength(100);
        builder.Property(a => a.LastName).IsRequired().HasMaxLength(100);
        builder.Property(a => a.Phone).IsRequired().HasMaxLength(20);
        builder.Property(a => a.AddressLine1).IsRequired().HasMaxLength(300);
        builder.Property(a => a.AddressLine2).HasMaxLength(300);
        builder.Property(a => a.City).IsRequired().HasMaxLength(100);
        builder.Property(a => a.District).IsRequired().HasMaxLength(100);
        builder.Property(a => a.ZipCode).HasMaxLength(10);
        builder.Property(a => a.Country).HasMaxLength(50);

        builder.HasOne(a => a.User)
            .WithMany(u => u.Addresses)
            .HasForeignKey(a => a.UserId)
            .OnDelete(DeleteBehavior.Cascade)
            .IsRequired(false);
    }
}
