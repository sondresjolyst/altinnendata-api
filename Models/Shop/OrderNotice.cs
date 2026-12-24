namespace altinnendata_api.Models.Shop
{
    /// <summary>The email an <see cref="OrderNotice"/> sends.</summary>
    public enum OrderNoticeKind { BuyerCancelled, BuyerRefunded, OwnerReservationEnded, BuyerReservationEnded, OwnerEmailNotSent }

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

        /// <summary>
        /// For <see cref="OrderNoticeKind.OwnerEmailNotSent"/>, the email that used all its tries:
        /// the confirmation or the owner's new order email of one round from <see cref="GaveUpOnOrder"/>, or a notice from
        /// <see cref="GaveUpOnNotice"/>.
        /// </summary>
        public string? GaveUpOn { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        /// <summary>When Brevo accepted the email.</summary>
        public DateTime? SentAt { get; set; }

        /// <summary>How many times the email was tried, and when last, so a retry can back off.</summary>
        public int Attempts { get; set; }
        public DateTime? AttemptedAt { get; set; }

        public const string ConfirmationGaveUpOn = "Confirmation";
        public const string OwnerNewOrderGaveUpOn = "OwnerNewOrder";

        public static string GaveUpOnNotice(OrderNoticeKind kind, int noticeId) => $"{kind}:{noticeId}";

        /// <summary>
        /// The key of the confirmation or the owner's new order email in round <paramref name="round"/> of the order,
        /// so a reservation from a payment link that gives up again is reported again.
        /// </summary>
        public static string GaveUpOnOrder(string email, int round) => $"{email}:{round}";

        /// <summary>The email a <see cref="GaveUpOn"/> value names: Confirmation, OwnerNewOrder or a notice kind.</summary>
        public static string KindOfGaveUpOn(string? gaveUpOn) => (gaveUpOn ?? "").Split(':')[0];

        /// <summary>The notices that go to the shop owner rather than the buyer.</summary>
        public static bool IsToOwner(OrderNoticeKind kind) =>
            kind is OrderNoticeKind.OwnerReservationEnded or OrderNoticeKind.OwnerEmailNotSent;
    }
}
