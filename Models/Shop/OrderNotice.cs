namespace altinnendata_api.Models.Shop
{
    /// <summary>The email an <see cref="OrderNotice"/> sends.</summary>
    public enum OrderNoticeKind { BuyerCancelled, BuyerRefunded, OwnerReservationEnded, BuyerReservationEnded }

    /// <summary>
    /// One email about an order change, saved together with the change. It is sent in the background and marked
    /// as sent once Brevo accepts it, so a crash after the change is saved never loses it.
    /// </summary>
    public class OrderNotice
    {
        public int Id { get; set; }
        public int OrderId { get; set; }
        public OrderNoticeKind Kind { get; set; }

        /// <summary>The refunded amount in øre, for <see cref="OrderNoticeKind.BuyerRefunded"/>.</summary>
        public int? AmountInOre { get; set; }

        /// <summary>The Vipps event or state that ended the reservation, for <see cref="OrderNoticeKind.OwnerReservationEnded"/>.</summary>
        public string? VippsEvent { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>When Brevo accepted the email.</summary>
        public DateTime? SentAt { get; set; }

        /// <summary>How many times the email was tried, and when last, so a retry can back off.</summary>
        public int Attempts { get; set; }
        public DateTime? AttemptedAt { get; set; }
    }
}
