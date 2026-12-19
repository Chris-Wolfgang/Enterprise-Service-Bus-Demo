using System.ComponentModel.DataAnnotations;

namespace EsbDemo.Web.Data.Erp;

/// <summary>
/// An order in the ERP, under the order number the ERP gave it when it answered <c>order.place</c>.
/// </summary>
public sealed class ErpOrder
{
    /// <summary>Gets or sets the ERP's order number, <c>ERP-nnnn</c>.</summary>
    [Key]
    [MaxLength(12)]
    public string OrderId { get; set; } = string.Empty;



    /// <summary>Gets or sets the reference the ordering system gave the order.</summary>
    [MaxLength(30)]
    public string? OrderRef { get; set; }



    /// <summary>Gets or sets the customer number the order is for.</summary>
    [MaxLength(8)]
    public string? CustomerId { get; set; }



    /// <summary>Gets or sets the order amount, as the ordering system sent it.</summary>
    [MaxLength(20)]
    public string? Amount { get; set; }



    /// <summary>Gets or sets when the ERP added the order.</summary>
    public DateTime AddDate { get; set; }
}
