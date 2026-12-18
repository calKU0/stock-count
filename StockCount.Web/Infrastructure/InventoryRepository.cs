using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace StockCount.Web.Infrastructure;

/// <summary>Read-only queries against the Comarch XL database. All writes go through the XL API.</summary>
public sealed class InventoryRepository(IConfiguration configuration, IOptions<InventoryOptions> options)
{
    private const int ReadingObjectType = 1536;
    private const int WarehouseObjectType = 208;

    private readonly string _connectionString = configuration.GetConnectionString("XL")
        ?? throw new InvalidOperationException("Missing ConnectionStrings:XL.");
    private readonly InventoryOptions _options = options.Value;

    private SqlConnection Connect() => new(_connectionString);

    // XL columns are varchar; an nvarchar parameter would force an index scan
    private static DbString Ansi(string value, int length = 40) => new() { Value = value, IsAnsi = true, Length = length };

    private const string ReadingItemColumns = @"
        IOT_Id as Id, IOT_InOLp as [LineNo], IOT_TwrNumer as ProductId, Twr_Kod as Code, Twr_Nazwa as Name,
        Twr_Jm as Unit, IOT_Ilosc as Quantity";

    /// <summary>The operator's acronym and password from dbo.KontrolaPakowaniaOperatorzy, or null if there is no such operator.</summary>
    public async Task<OperatorCredentials?> FindOperatorAsync(string acronym)
    {
        await using var c = Connect();
        return await c.QueryFirstOrDefaultAsync<OperatorCredentials>(
            "select top 1 Operator as Acronym, Haslo as Password from dbo.KontrolaPakowaniaOperatorzy where Operator = @acronym",
            new { acronym });
    }

    /// <summary>Inventory warehouses that have open readings available to the operator.</summary>
    public async Task<IReadOnlyList<string>> GetWarehousesAsync(string operatorAcronym, bool all)
    {
        await using var c = Connect();
        var result = await c.QueryAsync<string>(@"
            select distinct MAG_Kod
            from cdn.InwNag
            join cdn.InwArk on InN_Id = InA_InNId
            join cdn.InwOdc on InA_Id = InO_InAId
            join cdn.InwMag on InN_Id = InM_InNId
            join cdn.Magazyny on Mag_GIDNumer = InM_MagNumer
            join cdn.Atrybuty on Mag_GIDNumer = Atr_ObiNumer
            where InO_Stan = 0 and Atr_ObiTyp = @warehouseType and Atr_AtkId = @warehouseAttribute and Atr_Wartosc = 'TAK'
              and (@all = 1 or exists (
                    select 1 from cdn.Atrybuty o
                    where o.Atr_ObiNumer = InO_Id and o.Atr_ObiTyp = @readingType and o.Atr_AtkId = @operatorAttribute
                      and o.Atr_Wartosc = @operatorAcronym))
            order by MAG_Kod asc",
            new
            {
                warehouseType = WarehouseObjectType, readingType = ReadingObjectType,
                warehouseAttribute = _options.WarehouseAttributeId, operatorAttribute = _options.OperatorAttributeId,
                operatorAcronym = Ansi(operatorAcronym), all = all ? 1 : 0
            });
        return result.ToList();
    }

    public async Task<IReadOnlyList<ReadingSummary>> GetReadingsAsync(string warehouse, string operatorAcronym, bool all)
    {
        await using var c = Connect();
        var result = await c.QueryAsync<ReadingSummary>(@"
            select distinct InO_Id as Id, InO_Nazwa as Name, InA_Nazwa as Sheet
            from cdn.InwNag
            join cdn.InwArk on InN_Id = InA_InNId
            join cdn.InwOdc on InA_Id = InO_InAId
            join cdn.InwMag on InN_Id = InM_InNId
            join cdn.Magazyny on Mag_GIDNumer = InM_MagNumer
            where InO_Stan = 0 and MAG_Kod = @warehouse
              and (@all = 1 or exists (
                    select 1 from cdn.Atrybuty
                    where Atr_ObiNumer = InO_Id and Atr_ObiTyp = @readingType and Atr_AtkId = @operatorAttribute
                      and Atr_Wartosc = @operatorAcronym))
            order by InO_Id asc",
            new
            {
                warehouse = Ansi(warehouse), operatorAcronym = Ansi(operatorAcronym), all = all ? 1 : 0,
                readingType = ReadingObjectType, operatorAttribute = _options.OperatorAttributeId
            });
        return result.ToList();
    }

    /// <summary>Returns the reading if it is open (InO_Stan = 0) and the operator may access it.</summary>
    public async Task<ReadingSummary?> GetReadingAsync(int readingId, string operatorAcronym, bool all)
    {
        await using var c = Connect();
        return await c.QueryFirstOrDefaultAsync<ReadingSummary>(@"
            select InO_Id as Id, InO_Nazwa as Name, InA_Nazwa as Sheet
            from cdn.InwOdc
            join cdn.InwArk on InA_Id = InO_InAId
            where InO_Id = @readingId and InO_Stan = 0
              and (@all = 1 or exists (
                    select 1 from cdn.Atrybuty
                    where Atr_ObiNumer = InO_Id and Atr_ObiTyp = @readingType and Atr_AtkId = @operatorAttribute
                      and Atr_Wartosc = @operatorAcronym))",
            new
            {
                readingId, operatorAcronym = Ansi(operatorAcronym), all = all ? 1 : 0,
                readingType = ReadingObjectType, operatorAttribute = _options.OperatorAttributeId
            });
    }

    /// <summary>Whether the warehouse belongs to the inventory of the reading.</summary>
    public async Task<bool> IsReadingWarehouseAsync(int readingId, string warehouse)
    {
        await using var c = Connect();
        return await c.ExecuteScalarAsync<int>(@"
            select count(*)
            from cdn.InwOdc
            join cdn.InwArk on InA_Id = InO_InAId
            join cdn.InwMag on InM_InNId = InA_InNId
            join cdn.Magazyny on Mag_GIDNumer = InM_MagNumer
            where InO_Id = @readingId and MAG_Kod = @warehouse", new { readingId, warehouse = Ansi(warehouse) }) > 0;
    }

    /// <summary>Stock for the confirmation threshold. Never sent to the browser (blind counting).</summary>
    public async Task<decimal> GetStockAsync(int productId, string warehouse)
    {
        await using var c = Connect();
        return await c.ExecuteScalarAsync<decimal>(@"
            select isnull(sum(TwZ_IlMag), 0)
            from cdn.TwrZasoby
            join cdn.Magazyny on Mag_GIDNumer = TwZ_MagNumer
            where TwZ_TwrNumer = @productId and MAG_Kod = @warehouse", new { productId, warehouse = Ansi(warehouse) });
    }

    /// <summary>Finds a product by a code from TwrKody (base or auxiliary unit), then by the EAN on the product card.</summary>
    public async Task<Product?> FindProductByEanAsync(string ean)
    {
        await using var c = Connect();
        return await c.QueryFirstOrDefaultAsync<Product>(@"
            select top 1 ProductId, Code, Name, Unit,
                   case when CodeUnit <> Unit then CodeUnit end as CodeUnit,
                   case when CodeUnit <> Unit then ConversionFactor end as ConversionFactor
            from (
                -- base unit codes have no TwrJm row, only auxiliary units do
                select 1 as Priority, Twr_GIDNumer as ProductId, Twr_Kod as Code, Twr_Nazwa as Name, Twr_Jm as Unit,
                       TwJ_JmZ as CodeUnit, cast(TwJ_PrzeliczL as decimal(15,4)) / nullif(TwJ_PrzeliczM, 0) as ConversionFactor
                from cdn.TwrKody
                join cdn.TwrKarty on Twr_GIDNumer = TwK_TwrNumer
                left join cdn.TwrJm on TwJ_TwrNumer = TwK_TwrNumer and TwJ_JmZ = TwK_Jm
                where TwK_Kod = @ean
                union all
                select 2, Twr_GIDNumer, Twr_Kod, Twr_Nazwa, Twr_Jm, null, null
                from cdn.TwrKarty
                where Twr_Ean = @ean
            ) t
            order by Priority", new { ean = Ansi(ean) });
    }

    public async Task<Product?> GetProductAsync(int productId)
    {
        await using var c = Connect();
        return await c.QueryFirstOrDefaultAsync<Product>(@"
            select Twr_GIDNumer as ProductId, Twr_Kod as Code, Twr_Nazwa as Name, Twr_Jm as Unit,
                   cast(null as varchar(10)) as CodeUnit, cast(null as decimal(15,4)) as ConversionFactor
            from cdn.TwrKarty
            where Twr_GIDNumer = @productId", new { productId });
    }

    public async Task<IReadOnlyList<ReadingItem>> GetItemsAsync(int readingId)
    {
        await using var c = Connect();
        var result = await c.QueryAsync<ReadingItem>($@"
            select {ReadingItemColumns}
            from cdn.InwOdcTwr
            join cdn.TwrKarty on Twr_GIDNumer = IOT_TwrNumer
            where IOT_InOId = @readingId
            order by IOT_InOLp desc", new { readingId });
        return result.ToList();
    }

    public async Task<ReadingItem?> GetItemAsync(int readingId, int itemId)
    {
        await using var c = Connect();
        return await c.QueryFirstOrDefaultAsync<ReadingItem>($@"
            select {ReadingItemColumns}
            from cdn.InwOdcTwr
            join cdn.TwrKarty on Twr_GIDNumer = IOT_TwrNumer
            where IOT_InOId = @readingId and IOT_Id = @itemId", new { readingId, itemId });
    }

    /// <summary>The item holding a product (XL sums quantities of the same product into one item).</summary>
    public async Task<ReadingItem?> GetItemByProductAsync(int readingId, int productId)
    {
        await using var c = Connect();
        return await c.QueryFirstOrDefaultAsync<ReadingItem>($@"
            select top 1 {ReadingItemColumns}
            from cdn.InwOdcTwr
            join cdn.TwrKarty on Twr_GIDNumer = IOT_TwrNumer
            where IOT_InOId = @readingId and IOT_TwrNumer = @productId
            order by IOT_InOLp desc", new { readingId, productId });
    }

    public async Task<IReadOnlyList<SheetProduct>> GetSheetProductsAsync(int readingId)
    {
        await using var c = Connect();
        var result = await c.QueryAsync<SheetProduct>(@"
            select distinct Twr_GIDNumer as ProductId, Twr_Kod as Code, Twr_Nazwa as Name, isnull(Twr_Ean, '') as Ean
            from cdn.InwArk
            join cdn.InwOdc on InA_Id = InO_InAId
            join cdn.InwArkTwr on InA_Id = IAT_InAId
            join cdn.InwTwr on InT_Id = IAT_InTId
            join cdn.TwrKarty on Twr_GIDNumer = InT_TwrNumer
            where InO_Id = @readingId
            order by Twr_Kod asc", new { readingId });
        return result.ToList();
    }
}
