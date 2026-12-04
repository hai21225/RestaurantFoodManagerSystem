public class KitchenOrder
{
    public int KitchenOrderId { get; set; }
    public int OrderId { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime SentAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int Priority { get; set; }

    /// <summary>Người thực sự gửi lượt món này; null với phiếu cũ chưa có bằng chứng.</summary>
    public int? SubmittedByUserId { get; set; }
    /// <summary>Nhóm vai trò tại lúc gửi, không phân loại lại theo vai trò hiện tại.</summary>
    public string? SubmittedByType { get; set; }
    public string? SubmissionKind { get; set; }

}
