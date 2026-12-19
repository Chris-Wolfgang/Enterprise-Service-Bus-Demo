namespace EsbDemo.Web.Data.Erp;

/// <summary>
/// A copy of the ERP's customers and orders at one moment, as a backup the ERP can be restored to.
/// </summary>
/// <param name="TakenAt">When the snapshot was taken.</param>
/// <param name="Customers">Copies of every customer row.</param>
/// <param name="Orders">Copies of every order row.</param>
public sealed record ErpSnapshot(DateTimeOffset TakenAt, IReadOnlyList<CustMast> Customers, IReadOnlyList<ErpOrder> Orders);
