using System.Net;
using System.Text.Json;
using TORSEPAN.Panel.Models;

namespace TORSEPAN.Panel.Services.Api;

public sealed class BowlService
{
    private readonly ApiClient _api;

    public BowlService(ApiClient api)
    {
        _api = api;
    }

    public async Task<IReadOnlyList<BowlDto>> GetAsync()
    {
        var result = await _api.GetAsync<PagedResult<BowlDto>>("bowls");
        return result?.Items ?? [];
    }

    public Task<PagedResult<BowlDto>?> GetPageAsync(int page, int pageSize = 20,
        int? bowlType = null, bool? hasNotes = null, Guid? materialId = null, Guid? scaleId = null, int? stage = null,
        bool productionOnly = false)
    {
        var values = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (bowlType.HasValue) values.Add($"bowlType={bowlType}");
        if (hasNotes.HasValue) values.Add($"hasNotes={hasNotes.Value.ToString().ToLowerInvariant()}");
        if (materialId.HasValue) values.Add($"materialId={materialId}");
        if (scaleId.HasValue) values.Add($"scaleId={scaleId}");
        if (stage.HasValue) values.Add($"stage={stage}");
        if (productionOnly) values.Add("productionOnly=true");
        return _api.GetAsync<PagedResult<BowlDto>>("bowls?" + string.Join("&", values));
    }

    public Task ReturnToExportPackagingAsync(Guid id) =>
        _api.PostAsync<object, object?>($"bowls/{id}/rollback?expectedStage={(int)TORSEPAN.Domain.Enums.ProductionStage.ExportWarehouse}", new { });

    public Task RollbackAsync(Guid id) => _api.PostAsync<object, object?>($"bowls/{id}/rollback", new { });

    public Task<SuggestedBowlCodeDto?> GetSuggestedCodeAsync(Guid? materialId=null,int? bowlType=null)
    {
        var query=materialId.HasValue&&bowlType.HasValue?$"?materialId={materialId}&bowlType={bowlType}":"";
        return _api.GetAsync<SuggestedBowlCodeDto>($"bowls/suggested-code{query}");
    }

    public Task DeleteAsync(Guid id) => _api.DeleteAsync($"bowls/{id}");

    public async Task<Guid?> CreateAsync(CreateBowlRequest request)
    {
        try
        {
            var response = await _api.PostAsync<CreateBowlRequest, JsonElement>(
                "bowls",
                request);

            if (response.ValueKind == JsonValueKind.Object &&
                response.TryGetProperty("id", out var idElement) &&
                idElement.ValueKind == JsonValueKind.String &&
                Guid.TryParse(idElement.GetString(), out var id))
            {
                return id;
            }

            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
        {
            throw new Exception("کد تولید تکراری است یا موجودی کاسه انتخاب‌شده کافی نیست.");
        }
    }

    public Task<DimpleBowlDto?> GetForDimplingAsync(string productionCode)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.GetAsync<DimpleBowlDto>($"bowls/dimpling/{code}");
    }

    public Task<DimpleBowlDto?> CompleteDimplingAsync(
        string productionCode,
        int duration,
        Guid scaleId,
        bool isCustom = false)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/dimpling/{code}/complete",
            new { Duration = duration, ScaleId = scaleId, IsCustom = isCustom });
    }

    public Task<DimpleBowlDto?> CompleteShapeAsync(
        string productionCode,
        int duration, Guid? scaleId = null, Guid? stretchUserId = null, Guid? noteAreaUserId = null, Guid? editUserId = null, int? noteCount = null)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/shape/complete",
            new { Duration = duration, ScaleId = scaleId, StretchUserId = stretchUserId, NoteAreaUserId = noteAreaUserId, EditUserId = editUserId, NoteCount = noteCount });
    }

    public Task<DimpleBowlDto?> CompleteBakeAsync(string productionCode)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/bake/complete",
            new { });
    }

    public Task<DimpleBowlDto?> CompleteTuneAsync(
        string productionCode,
        int duration)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/tune/complete",
            new { Duration = duration });
    }

    public Task<bool> AddProductionNoteAsync(string productionCode, string description)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, bool>($"bowls/production/{code}/notes", new { Description = description });
    }

    public async Task<IReadOnlyList<ShapeEditDto>> GetShapeEditsAsync(string code)=>await _api.GetAsync<List<ShapeEditDto>>($"shape-edits/{Uri.EscapeDataString(code.Trim())}")??[];
    public Task<object?> AddShapeContributorsAsync(string code,ShapeEditRequest request)=>_api.PutAsync<ShapeEditRequest,object>($"shape-edits/{Uri.EscapeDataString(code.Trim())}",request);

    public async Task<IReadOnlyList<ShaperDto>> GetShapersAsync()
        => await _api.GetAsync<List<ShaperDto>>("bowls/production/shapers") ?? [];

    public Task<bool> AddInstrumentNoteAsync(string productionCode, string description)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, bool>($"bowls/production/{code}/notes", new { Description = description, IsInstrumentNote = true });
    }

    public Task<DimpleBowlDto?> SendGlueBowlToExportAsync(string productionCode)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>($"bowls/production/{code}/glue/send-to-export", new { });
    }

    public Task<object?> SellExportItemsAsync(IEnumerable<ExportWarehouseItemDto> items,string? buyer,string? phone,Guid? partyId,string? destination,decimal? price,decimal? received,decimal? profit,int currency,int profitCurrency,bool export,Guid? source,Guid? referrer)
        => _api.OrderActionAsync<object,object?>("export-warehouse/ship",new {Items=items.Select(x=>new{x.Id,x.ItemType}).ToArray(),BuyerName=buyer,BuyerPhoneNumber=phone,PartyId=partyId,Destination=destination,ShippingMethod=(string?)null,IsSettled=(bool?)null,Price=price,ReceivedAmount=received,NetProfit=profit,PriceCurrency=currency,ProfitCurrency=profitCurrency,IsExportSale=export,LeadSourceId=source,ReferrerId=referrer,FinancialsSpecified=true});

    public Task<object?> ShipExportItemsAsync(IEnumerable<ExportWarehouseItemDto> items, string? buyerName,
        Guid? partyId, string? destination, string? shippingMethod, bool? isSettled)
        => _api.PostAsync<object, object?>("export-warehouse/ship", new
        {
            Items = items.Select(x => new { x.Id, x.ItemType }).ToArray(), BuyerName = buyerName,
            PartyId = partyId, Destination = destination, ShippingMethod = shippingMethod, IsSettled = isSettled
        });

    public Task<DimpleBowlDto?> CompleteTuneForExportAsync(string productionCode, int duration)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>($"bowls/production/{code}/tune/export", new { Duration = duration });
    }

    public Task<DimpleBowlDto?> CompleteExportPackagingAsync(string productionCode)
        => CompleteExportPackagingAsync(productionCode, 1);
    public Task<DimpleBowlDto?> CompleteExportPackagingAsync(string productionCode, int exportWarehouseLocation)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>($"bowls/production/{code}/export-packaging/complete", new { ExportWarehouseLocation = exportWarehouseLocation });
    }
    public Task<DimpleBowlDto?> ReturnExportBowlToGlueAsync(string productionCode)
    { var code=Uri.EscapeDataString(productionCode.Trim()); return _api.PostAsync<object,DimpleBowlDto>($"bowls/production/{code}/export-packaging/send-to-glue",new{}); }

    public async Task<IReadOnlyList<ExportWarehouseItemDto>> GetExportWarehouseAsync()
        => await _api.GetAsync<List<ExportWarehouseItemDto>>("export-warehouse") ?? [];

    public Task ChangeExportWarehouseLocationAsync(string itemType, Guid id, int location)
        => _api.PutAsync<object, object?>($"export-warehouse/{itemType}/{id}/location", new { Location = location });

    public Task ShipExportBowlAsync(Guid id)
        => _api.PostAsync<object, object?>($"bowls/export-warehouse/{id}/ship", new { });

    public Task ShipExportBowlsAsync(IReadOnlyCollection<Guid> ids, string? buyerName, Guid? partyId,
        string? destination, string? shippingMethod, bool? isSettled)
        => _api.PostAsync<object, object?>("bowls/export-warehouse/ship", new
        {
            BowlIds = ids, BuyerName = buyerName, PartyId = partyId, Destination = destination,
            ShippingMethod = shippingMethod, IsSettled = isSettled
        });

    public Task<DimpleBowlDto?> CompleteGlueAsync(
        string productionCode,
        string pairedProductionCode,
        Guid scaleId)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/glue/complete",
            new { PairedProductionCode = pairedProductionCode.Trim(), ScaleId = scaleId });
    }

    public Task<DimpleBowlDto?> ReleaseFromGlueRoomAsync(string productionCode)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/glue-room/release",
            new { });
    }

    public Task<DimpleBowlDto?> CompleteFinalTuneAsync(string productionCode, int duration)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/final-tune/complete",
            new { Duration = duration });
    }

    public Task<DimpleBowlDto?> CompleteQualityControlAsync(
        string productionCode,
        bool approved,
        string? rejectionReason = null,
        string? details = null,
        int? qualityWarehouseId = null,
        int? exportWarehouseLocation = null)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/qc/complete",
            new { Approved = approved, RejectionReason = rejectionReason, Details = details, QualityWarehouseId = qualityWarehouseId, ExportWarehouseLocation = exportWarehouseLocation });
    }

    public Task<DimpleBowlDto?> CompletePackagingAsync(string productionCode, IReadOnlyCollection<Guid> materialIds, int? exportWarehouseLocation = null)
    {
        var code = Uri.EscapeDataString(productionCode.Trim());
        return _api.PostAsync<object, DimpleBowlDto>(
            $"bowls/production/{code}/packaging/complete",
            new { MaterialIds = materialIds, ExportWarehouseLocation = exportWarehouseLocation });
    }
}

public sealed class ShaperDto { public Guid Id { get; set; } public string UserName { get; set; } = string.Empty; public string FullName { get; set; } = string.Empty; }
