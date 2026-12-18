using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TORSEPAN.API.Controllers;
using TORSEPAN.Application.Orders;
using TORSEPAN.Application.Auth.Commands.CreateUser;
using TORSEPAN.Application.Auth.Commands.UpdateUser;
using TORSEPAN.Application.Auth.Commands.UpdateUserStatus;
using TORSEPAN.Application.Auth.Commands.DeleteUser;
using TORSEPAN.Application.Materials.Commands.CreateMaterial;
using TORSEPAN.Application.Materials.Commands.UpdateMaterial;
using TORSEPAN.Application.Materials.Commands.DeleteMaterial;
using TORSEPAN.Application.Scales;
using TORSEPAN.Infrastructure.Services;
using TORSEPAN.Domain.Enums;
namespace TORSEPAN.API.Offline;

public sealed partial class OfflineProductionService {
 private readonly Dictionary<Guid,Guid> workspaceAliases=new();
 private async Task<OfflineOperation> ResolveWorkspaceIdsAsync(OfflineOperation op,CancellationToken ct){
  workspaceAliases.Clear();
  var receipts=await db.OfflineReceipts.AsNoTracking().Where(x=>x.DeviceId==op.DeviceId).Select(x=>x.VersionsJson).ToListAsync(ct);
  var aliases=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
  foreach(var json in receipts)foreach(var p in JsonSerializer.Deserialize<Dictionary<string,string>>(json)!)if(p.Key.StartsWith("alias:"))aliases[p.Key[6..]]=p.Value;
  string Actual(string text){var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);while(aliases.TryGetValue(text,out var next)&&seen.Add(text))text=next;return text;}
  JsonNode? Replace(JsonNode? node){if(node is JsonValue value&&value.TryGetValue<string>(out var text)&&aliases.TryGetValue(text,out var actual))return JsonValue.Create(Actual(actual));if(node is JsonObject obj)foreach(var key in obj.Select(x=>x.Key).ToArray()){var v=Replace(obj[key]?.DeepClone());obj.Remove(key);obj[Actual(key)]=v;}if(node is JsonArray array)for(int i=0;i<array.Count;i++)array[i]=Replace(array[i]?.DeepClone());return node;}
  return Replace(JsonSerializer.SerializeToNode(op))!.Deserialize<OfflineOperation>()!;
 }
 private async Task CheckWorkspaceVersionAsync(Guid owner,OfflineOperation op,CancellationToken ct){
  var version=op.WorkspaceExpectedVersion;
  if(op.WorkspacePreviousOperationId is {} previous){var receipt=await db.OfflineReceipts.AsNoTracking().SingleOrDefaultAsync(x=>x.OperationId==previous&&x.DeviceId==op.DeviceId,ct);if(receipt is null)throw new OfflineProblem("dependency","ثبت قبلی هنوز تأیید نشده است.");version=JsonSerializer.Deserialize<Dictionary<string,string>>(receipt.VersionsJson)?.GetValueOrDefault("workspace");}
  // Opening stock appends a new registration; its controller independently checks
  // registration identity, duplicate codes and every referenced record. Unrelated
  // workspace edits must not invalidate it. Dependency receipts are still required.
  if(!string.IsNullOrEmpty(version)&&op.WorkspaceModule=="legacyStock"&&op.WorkspaceAction=="save")return;
  if(string.IsNullOrEmpty(version)||version!=(await WorkspaceAsync(owner,ct)).Version)throw new OfflineProblem("conflict","اطلاعات مدیریت در سرور تغییر کرده؛ ثبت محلی محفوظ است و نیاز به بررسی دارد.");
 }
 private T Controller<T>() where T:ControllerBase {var c=ActivatorUtilities.CreateInstance<T>(http.HttpContext!.RequestServices);c.ControllerContext=new ControllerContext{HttpContext=http.HttpContext!};return c;}
 private async Task ApplyWorkspaceAsync(OfflineOperation op,CancellationToken ct){
  if(op.WorkspaceData is not {} data)throw new OfflineProblem("invalid","اطلاعات ثبت کامل نیست.",400);
  T Read<T>()=>data.Deserialize<T>(WebJson)??throw new OfflineProblem("invalid","اطلاعات فرم معتبر نیست.",400);
  Guid Id()=>data.GetProperty("id").GetGuid();
  Guid? NullableId()=>data.TryGetProperty("id",out var v)&&v.ValueKind==JsonValueKind.String?v.GetGuid():null;
  void Alias(Guid actual){if(NullableId() is {} local&&local!=actual)workspaceAliases[local]=actual;}
  IActionResult? result=null;
  try {
   switch(op.WorkspaceModule,op.WorkspaceAction){
    case ("legacyStock","save"):{
     result=await Controller<LegacyStockController>().Create(Read<LegacyStockRequest>(),ct);
     if(result is OkObjectResult){
      var id=data.GetProperty("registrationId").GetGuid();var instrument=await db.Handpans.SingleAsync(x=>x.Id==id,ct);
      var assembly=await db.HandpanAssemblies.SingleAsync(x=>x.Id==instrument.AssemblyId,ct);
      workspaceAliases[data.GetProperty("localTopId").GetGuid()]=assembly.TopBowlId;
      workspaceAliases[data.GetProperty("localBottomId").GetGuid()]=assembly.BottomBowlId;
      workspaceAliases[data.GetProperty("localAssemblyId").GetGuid()]=assembly.Id;
     }break;}
    case ("hallProfitPayments","save"):{
     var request=Read<HallPaymentRequest>();var existed=await db.HallProfitPayments.AnyAsync(x=>x.Id==request.Id,ct);
     result=await Controller<ProfitSharingController>().PayHall(request);
     if(!existed&&result is OkObjectResult){var payment=await db.HallProfitPayments.SingleAsync(x=>x.Id==request.Id,ct);db.Entry(payment).Property(x=>x.PaidAt).CurrentValue=op.OccurredUtc;}
     break;}
    case ("profitRules","save"):{
     result=await Controller<ProfitSharingController>().SaveRules(data.GetProperty("changes").Deserialize<List<ProfitRuleUpdate>>(WebJson)!);
     if(result is OkObjectResult)foreach(var change in data.GetProperty("changes").EnumerateArray()){
      var action=change.GetProperty("action").GetInt32();var stored=await db.SaleProfitRules.SingleAsync(x=>(int)x.Action==action,ct);
      workspaceAliases[change.GetProperty("localVersion").GetGuid()]=stored.Version;
     }break;}
    case ("workPlans","save"):{
     result=await Controller<WorkPlansController>().Save(Read<WorkPlansController.SaveRequest>(),ct);
     if(result is OkObjectResult)foreach(var row in data.GetProperty("users").EnumerateArray()){
      var userId=row.GetProperty("userId").GetGuid();var day=data.GetProperty("date").GetDateTime().Date;var exception=data.GetProperty("isException").GetBoolean();
      var stored=await db.WorkPlans.SingleAsync(x=>x.UserId==userId&&x.EffectiveDate==day&&x.IsException==exception,ct);
      workspaceAliases[row.GetProperty("localRevision").GetGuid()]=stored.Revision;
     }break;}
    case ("warehouses","save"):{var id=data.GetProperty("id").GetInt32();var warehouse=await db.InstrumentWarehouses.SingleOrDefaultAsync(x=>x.Id==id,ct);if(warehouse is null)throw new OfflineProblem("missing","انبار پیدا نشد.",404);
     var name=data.GetProperty("name").GetString()!;warehouse.Rename(name);if(await db.InstrumentWarehouses.AnyAsync(x=>x.Id!=id&&x.Name.ToUpper()==warehouse.Name.ToUpper(),ct))throw new OfflineProblem("duplicate","نام انبار تکراری است.");break;}
    case ("orders","save"):{var service=new CustomerOrderService(db,TimeProvider.System);var id=NullableId();if(id.HasValue&&await db.CustomerOrders.AnyAsync(x=>x.Id==id,ct)){var order=await db.CustomerOrders.AsNoTracking().SingleAsync(x=>x.Id==id,ct);var r=Read<SaveOrderDraftRequest>();if(order.IsDraft)await service.SaveDraftAsync(id,r,op.PerformerId,ct);else await service.UpdateOrderAsync(id.Value,r,ct);}else {var actual=await service.SaveDraftAsync(null,Read<SaveOrderDraftRequest>(),op.PerformerId,ct);Alias(actual);id=actual;}
     var stored=await db.CustomerOrders.AsNoTracking().Include(x=>x.Lines).SingleAsync(x=>x.Id==id,ct);var inputs=Read<SaveOrderDraftRequest>().Lines;for(int i=0;i<inputs.Count;i++)if(inputs[i].LineId is {} local){var line=stored.Lines.Single(x=>x.Position==i+1);if(local!=line.Id)workspaceAliases[local]=line.Id;}break;}
    case ("orders","finalize"):await new CustomerOrderService(db,TimeProvider.System).FinalizeAsync(Id(),data.GetProperty("version").GetInt32(),ct);break;
    case ("orders","assign"):await new CustomerOrderService(db,TimeProvider.System).AssignLineCodeAsync(Id(),data.GetProperty("lineId").GetGuid(),data.GetProperty("slot").GetInt32(),data.GetProperty("code").GetString()!,op.PerformerId,ct,data.TryGetProperty("expectedCode",out var ec)?ec.GetString()??"":"");break;
    case ("orders","delete"):await new CustomerOrderService(db,TimeProvider.System).DeleteAsync(Id(),ct);break;
    case ("parties","save"):{var c=new AccountingController(db){ControllerContext=new ControllerContext{HttpContext=http.HttpContext!}};if(NullableId() is {} id&&await db.AccountingParties.AnyAsync(x=>x.Id==id,ct))result=await c.UpdateParty(id,Read<PartyRequest>(),ct);else{result=await c.AddParty(Read<PartyRequest>(),ct);Alias(ResultId(result));}break;}
    case ("parties","delete"):result=await Controller<AccountingController>().DeleteParty(Id(),ct);break;
    case ("documents","save"):result=await Controller<AccountingController>().AddDocument(Read<DocumentRequest>(),ct);Alias(ResultId(result));break;
    case ("documents","payment"):result=await Controller<AccountingController>().AddPayment(Id(),Read<PaymentRequest>(),ct);break;
    case ("users","save"):{if(NullableId() is {} id&&await db.Users.AnyAsync(x=>x.Id==id,ct))await mediator.Send(Read<UpdateUserCommand>() with {UserId=id},ct);else Alias(await mediator.Send(Read<CreateUserCommand>(),ct));break;}
    case ("users","status"):if(Id()==op.PerformerId)throw new OfflineProblem("owner","حساب ثبت‌کننده را در حالت آفلاین غیرفعال نکنید.",400);await mediator.Send(new UpdateUserStatusCommand(Id(),data.GetProperty("isActive").GetBoolean()),ct);break;
    case ("users","delete"):await mediator.Send(new DeleteUserCommand(Id(),op.PerformerId),ct);break;
    case ("scales","save"):{if(NullableId() is {} id&&await db.Scales.AnyAsync(x=>x.Id==id,ct))await mediator.Send(new RenameScaleCommand(id,data.GetProperty("name").GetString()!),ct);else Alias(await mediator.Send(Read<CreateScaleCommand>(),ct));break;}
    case ("scales","delete"):await mediator.Send(new DeactivateScaleCommand(Id(),data.GetProperty("usage").GetInt32()),ct);break;
    case ("materials","save"):{if(NullableId() is {} id&&await db.Materials.AnyAsync(x=>x.Id==id,ct))await mediator.Send(new UpdateMaterialCommand(id,data.GetProperty("name").GetString()!),ct);else Alias(await mediator.Send(Read<CreateMaterialCommand>(),ct));break;}
    case ("materials","delete"):await mediator.Send(new DeleteMaterialCommand(Id()),ct);break;
    case ("designTypes","save"):{var c=Controller<DesignsController>();if(NullableId() is {} id&&await db.DesignTypes.AnyAsync(x=>x.Id==id,ct))result=await c.UpdateType(id,Read<DesignTypeRequest>(),ct);else{result=await c.AddType(Read<DesignTypeRequest>(),ct);Alias(ResultId(result));}break;}
    case ("designTypes","delete"):result=await Controller<DesignsController>().DeleteType(Id(),ct);break;
    case ("sources","save"):result=await Controller<SalesAttributionController>().AddSource(Read<NameRequest>(),ct);Alias(ResultId(result));break;
    case ("referrers","save"):result=await Controller<SalesAttributionController>().AddReferrer(Read<NameRequest>(),ct);Alias(ResultId(result));break;
    case ("marketing","save"):{var r=Read<MarketingLeadRequest>();if(r.Id.HasValue&&!await db.MarketingLeads.AnyAsync(x=>x.Id==r.Id,ct))r=r with {Id=null};result=await Controller<MarketingController>().Save(r,ct);Alias(ResultId(result));break;}
    case ("marketing","activity"):result=await Controller<MarketingController>().AddActivity(Id(),Read<MarketingActivityRequest>(),ct);break;
    case ("rates","save"):{var r=Read<PayrollRateRequest>();if(r.Id.HasValue&&!await db.PayrollRates.AnyAsync(x=>x.Id==r.Id,ct))r=r with {Id=null};result=await Controller<PayrollController>().SaveRate(r,ct);var rate=await db.PayrollRates.AsNoTracking().FirstOrDefaultAsync(x=>x.Action==(TORSEPAN.Domain.Enums.ProductionAction)r.Action&&x.IsExport==r.IsExport&&x.IsCustom==r.IsCustom&&x.MaterialId==r.MaterialId&&x.BowlType==(TORSEPAN.Domain.Enums.BowlType?)r.BowlType&&x.ScaleId==r.ScaleId,ct);if(rate is not null)Alias(rate.Id);break;}
    case ("rates","delete"):result=await Controller<PayrollController>().DeleteRate(Id(),ct);break;
    case ("payments","save"):{var c=Controller<PayrollController>();var r=Read<PayrollPaymentRequest>();var preview=await c.Get(r.From,r.To,r.ReadyForQc,r.ReadyForPackaging,r.EnteredWarehouse,r.ReadyForExportPackaging,r.ExportWarehouse,ct);if(preview is OkObjectResult ok&&data.TryGetProperty("totalAmount",out var expected)){var calc=JsonSerializer.SerializeToElement(ok.Value,WebJson);var total=calc.GetProperty("lines").EnumerateArray().Sum(x=>x.GetProperty("total").GetDecimal());if(total!=expected.GetDecimal())throw new OfflineProblem("payroll","مبلغ محلی با محاسبه سرور متفاوت است؛ ثبت محفوظ ماند و باید بررسی شود.");}result=await c.MarkPaid(r,ct);Alias(ResultId(result));break;}
    case ("payments","accounting"):result=await Controller<PayrollController>().SendPaymentToAccounting(Id(),ct);break;
    case ("events","exclude"):result=await Controller<PayrollExclusionsController>().Save(Read<PayrollExclusionSave>(),ct);break;
    case ("messages","save"):result=await Controller<NotificationsController>().Send(Read<SendWorkshopMessage>(),ct);break;
    case ("shape","contributors"):{var request=Read<ShapeEditRequest>();if(data.TryGetProperty("localOperationId",out var local)&&local.ValueKind==JsonValueKind.String){var receipt=await db.OfflineReceipts.AsNoTracking().SingleOrDefaultAsync(x=>x.OperationId==local.GetGuid()&&x.DeviceId==op.DeviceId,ct)??throw new OfflineProblem("dependency","ثبت شیپ قبلی هنوز تأیید نشده است.");var ids=JsonSerializer.Deserialize<Dictionary<string,string>>(receipt.VersionsJson)!.Where(x=>x.Key.StartsWith("performerEvent:")).Select(x=>Guid.Parse(x.Value)).ToArray();var ev=await db.ProductionEvents.AsNoTracking().SingleAsync(x=>ids.Contains(x.Id)&&x.Action==TORSEPAN.Domain.Enums.ProductionAction.Shape&&!x.Description.StartsWith("NOTE:"),ct);request=request with{EventId=ev.Id,ExpectedDescription=ev.Description};}result=await Controller<ShapeEditsController>().Update(data.GetProperty("code").GetString()!,request,ct);break;}
    case ("designRegistrations","delete"):{var id=Id();if(!await db.ProductionEvents.AnyAsync(x=>x.Id==id,ct)){var receipt=await db.OfflineReceipts.AsNoTracking().SingleOrDefaultAsync(x=>x.OperationId==id&&x.DeviceId==op.DeviceId,ct)??throw new OfflineProblem("dependency","ثبت دیزاین هنوز تأیید نشده است.");var ids=JsonSerializer.Deserialize<Dictionary<string,string>>(receipt.VersionsJson)!.Where(x=>x.Key.StartsWith("performerEvent:")).Select(x=>Guid.Parse(x.Value)).ToArray();id=await db.ProductionEvents.Where(x=>ids.Contains(x.Id)&&x.Action==TORSEPAN.Domain.Enums.ProductionAction.Design).Select(x=>x.Id).SingleAsync(ct);}result=await Controller<DesignsController>().DeleteRegistration(id,ct);break;}
    case ("production","rollback"):
    case ("production","delete"):{var bowl=await BowlAsync(data.GetProperty("code").GetString()!,ct);bool done;if(data.GetProperty("kind").GetString()=="handpan"){var instrument=await InstrumentAsync(bowl,ct);done=op.WorkspaceAction=="rollback"?await new ProductionRollbackService(db).RollbackHandpanAsync(instrument.Id,ct):await new ProductionDeletionService(db).DeleteHandpanAsync(instrument.Id,ct);}else done=op.WorkspaceAction=="rollback"?await new ProductionRollbackService(db).RollbackBowlAsync(bowl.Id,ct,data.TryGetProperty("expectedStage", out var expectedStage) ? (ProductionStage?)expectedStage.GetInt32() : null):await new ProductionDeletionService(db).DeleteBowlAsync(bowl.Id,ct);if(!done)throw new OfflineProblem("stage","بازگردانی یا حذف با وضعیت فعلی سازگار نیست.");break;}
    case ("production","assemble"):{var top=await BowlAsync(data.GetProperty("topCode").GetString()!,ct);var bottom=await BowlAsync(data.GetProperty("bottomCode").GetString()!,ct);Alias(await mediator.Send(new TORSEPAN.Application.Handpans.Commands.CreateHandpan.CreateHandpanCommand(top.Id,bottom.Id,data.GetProperty("serialNumber").GetString()!),ct));break;}
    case ("production","exportLocation"):{var bowl=await BowlAsync(data.GetProperty("code").GetString()!,ct);var kind=data.GetProperty("kind").GetString()!;var id=kind=="handpan"?(await InstrumentAsync(bowl,ct)).Id:bowl.Id;result=await Controller<ExportWarehouseController>().ChangeLocation(kind,id,Read<ChangeLocationRequest>(),ct);break;}
    case ("production","saleUpdate"):{var bowl=await BowlAsync(data.GetProperty("code").GetString()!,ct);result=await Controller<ProductionController>().UpdateSale((await InstrumentAsync(bowl,ct)).Id,Read<SellHandpanRequest>());break;}
    case ("materials","threshold"):result=await Controller<MaterialsController>().SetThreshold(Id(),Read<LowStockThresholdRequest>(),ct);break;
    case ("materials","templates"):result=await Controller<MaterialsController>().SetBowlCodeTemplates(Id(),Read<BowlCodeTemplatesRequest>(),ct);break;
    case ("users","order"):result=await Controller<PayrollController>().SaveOrder(data.GetProperty("items").Deserialize<List<UserOrderRequest>>(WebJson)!,ct);break;
    case ("events","excludeBatch"):result=await Controller<PayrollExclusionsController>().SaveBatch(Read<PayrollExclusionBatchSave>(),ct);break;
    case ("messages","readConversation"):result=await Controller<NotificationsController>().ReadConversation(data.GetProperty("peer").GetGuid(),Read<ReadChatMessages>(),ct);break;
    case ("avatars","save"):result=await Controller<MyProfileController>().Avatar(Read<OwnAvatar>(),ct);break;
    case ("messages","read"):result=await Controller<NotificationsController>().MarkRead(Id(),ct);break;
    default:throw new OfflineProblem("unsupported","عملیات مدیریت پشتیبانی نمی‌شود.",400);
   }
   if(result is ObjectResult obj&&obj.StatusCode>=400)throw new OfflineProblem("validation",JsonSerializer.Serialize(obj.Value,WebJson),obj.StatusCode.Value);
   if(result is StatusCodeResult status&&status.StatusCode>=400)throw new OfflineProblem("validation","ثبت معتبر نیست یا رکورد پیدا نشد.",status.StatusCode);
  }catch(Exception ex)when(ex is OrderValidationException or ArgumentException or KeyNotFoundException or InvalidOperationException or JsonException or FormatException){throw new OfflineProblem("validation",ex.Message,422);}
 }
 private static Guid ResultId(IActionResult result){if(result is ObjectResult obj&&!(obj.StatusCode>=400)){var data=JsonSerializer.SerializeToElement(obj.Value,WebJson);if(data.ValueKind==JsonValueKind.String)return data.GetGuid();if(data.TryGetProperty("id",out var id))return id.GetGuid();}return Guid.Empty;}
}
