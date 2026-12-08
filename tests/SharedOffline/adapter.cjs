const test=require('node:test'),assert=require('node:assert/strict'),crypto=require('node:crypto');global.crypto=crypto.webcrypto;
const model=require('../../android/app/src/main/assets/offline/model.js'),workspace=require('../../android/app/src/main/assets/offline/workspace.js'),{create}=require('../../TORSEPAN.Panel.Offline/wwwroot/offline-panel.js');
const {fixture,harness,id}=require('./fixture.cjs');
test('same owner can tune offline and immediately see next stage',()=>{const h=harness();assert.equal(h.api.session().ready,true);const r=h.request('POST','bowls/production/VS-001/tune/complete',{duration:3});assert.equal(r.status,200);assert.equal(h.state.operations.length,1);assert.equal(h.state.operations[0].body.performerId,id(1));assert.equal(model.project(h.state.snapshot,h.state.operations)[0].stage,10);});
test('disk failure never reports successful save or advances stage',()=>{const h=harness();h.fail();assert.equal(h.request('POST','bowls/production/VS-001/tune/complete',{duration:3}).status,409);assert.equal(h.state.operations.length,0);assert.equal(model.project(h.state.snapshot,[])[0].stage,8);});
test('draft creation and draft edit both return GUID and retain stable line identities',()=>{const h=harness(),data={customerName:'A',durationDays:7,version:1,lines:[{lineId:null,scaleId:id(4),quantity:1}]};const first=h.request('POST','orders/drafts',data);assert.equal(first.status,200);assert.match(first.value,/^[a-f0-9-]{36}$/);const saved=h.state.operations[0].body.workspaceData;assert.ok(saved.lines[0].lineId);const edit=h.request('PUT','orders/'+first.value+'/draft',{...saved,version:1,customerName:'B'});assert.equal(edit.status,200);assert.equal(edit.value,first.value);assert.equal(h.state.operations[1].body.workspaceData.lines[0].lineId,saved.lines[0].lineId);assert.equal(h.request('GET','orders').value[0].customerName,'B');});
test('unknown nested endpoint cannot silently become a save',()=>{const h=harness();assert.equal(h.request('PUT','materials/'+id(5)+'/unknown',{quantity:4}).status,409);assert.equal(h.state.operations.length,0);});
test('new bowl consumes cached stock and duplicate code is rejected',()=>{const h=harness(),data={productionCode:'VS-002',materialId:id(5),bowlType:1,hasNotes:true};assert.equal(h.request('POST','bowls',data).status,200);assert.equal(h.request('GET','materials').value[0].topBowlQuantity,1);assert.equal(h.request('POST','bowls',data).status,409);});
test('material thresholds and code templates project immediately',()=>{const h=harness();assert.equal(h.request('PATCH','materials/'+id(5)+'/low-stock-threshold',{quantity:1,topQuantity:2,bottomQuantity:3}).status,200);assert.equal(h.request('PATCH','materials/'+id(5)+'/bowl-code-templates',{topTemplate:'S10000',bottomTemplate:'S20000'}).status,200);const m=h.request('GET','materials').value[0];assert.equal(m.topBowlLowStockThreshold,2);assert.equal(m.topBowlCodeTemplate,'S10000');});
test('rollback projects previous stage and delete restores stock',()=>{const h=harness();assert.equal(h.request('POST','bowls/'+id(3)+'/rollback',{}).status,200);assert.equal(model.project(h.state.snapshot,h.state.operations)[0].stage,6);assert.equal(h.request('DELETE','bowls/'+id(3)).status,200);assert.equal(model.project(h.state.snapshot,h.state.operations).length,0);assert.equal(h.request('GET','materials').value[0].topBowlQuantity,3);});
test('all report tabs work with cached data and expose six calendar months',()=>{const h=harness();assert.equal(h.request('GET','production/report').status,200);const r=h.request('GET','management-reports/production');assert.equal(r.status,200);assert.equal(r.value.trend.length,6);const inventory=h.request('GET','management-reports/inventory?kind=materials');assert.equal(inventory.status,200);assert.equal(inventory.value.stock[0].topQuantity,2);});
test('background pull timestamp alone does not reset read-page revision',()=>{const h=harness(),before=h.api.status().revision;h.state.snapshot.capturedUtc='2026-10-18T16:01:00Z';h.api.invalidate();assert.equal(h.api.status().revision,before);});
test('uncached snapshot stays unavailable without inventing success',()=>{const h=harness({snapshot:null,operations:[]});assert.equal(h.api.session().ready,false);assert.equal(h.request('POST','bowls',{}).status,409);});
test('unassembled bowl passport never collects other bowls through null handpan ids',()=>{const state=fixture(),owner=id(1);state.snapshot.workspace.sections.events=[{id:id(30),bowlId:id(3),handpanId:null,userId:owner,action:3,result:1,eventDate:'2026-10-18T10:00:00Z',description:'NOTE:only this bowl'},{id:id(31),bowlId:id(99),handpanId:null,userId:owner,action:3,result:1,eventDate:'2026-10-18T11:00:00Z',description:'NOTE:another bowl secret'},{id:id(32),bowlId:id(99),handpanId:null,userId:owner,action:6,result:1,eventDate:'2026-10-18T12:00:00Z',description:'Tune completed'}];const h=harness(state),r=h.request('GET','bowls/dimpling/VS-001');assert.equal(r.status,200);assert.deepEqual(r.value.notes,['مدیر: only this bowl']);assert.deepEqual(r.value.instrumentNotes,[]);assert.ok(!JSON.stringify(r.value).includes('another bowl secret'));assert.equal(r.value.history.length,0);const payroll=h.request('GET','payroll-exclusions/lookup?code=VS-001');assert.ok(!payroll.value.events.some(x=>x.id===id(32)));});
test('passport separates bowl notes and instrument notes and hides technical payloads',()=>{const state=fixture();state.snapshot.workspace.sections.events=[{id:id(40),bowlId:id(3),handpanId:null,userId:id(1),action:10,result:1,eventDate:'2026-10-18T09:00:00Z',description:'MATERIAL_STOCK:{"MaterialId":"secret-id","Reason":"\\u0645"}'},{id:id(41),bowlId:id(3),handpanId:null,userId:id(1),action:2,result:1,eventDate:'2026-10-18T10:00:00Z',description:'Dimple completed'},{id:id(42),bowlId:id(3),handpanId:null,userId:id(1),action:3,result:1,eventDate:'2026-10-18T11:00:00Z',description:'Shape completed|CONTRIB:Stretch='+id(1)},{id:id(43),bowlId:id(3),handpanId:null,userId:id(1),action:3,result:1,eventDate:'2026-10-18T12:00:00Z',description:'NOTE:normal note'},{id:id(44),bowlId:id(3),handpanId:null,userId:id(1),action:3,result:1,eventDate:'2026-10-18T13:00:00Z',description:'NOTE:INSTRUMENT:12:important note'}];state.snapshot.passports.records=[{code:'VS-001',operations:[{id:id(40),action:'ثبت اولیه',description:'MATERIAL_STOCK:raw export data',date:'2026-10-18T09:00:00Z'}]}];const r=harness(state).request('GET','bowls/dimpling/VS-001');assert.equal(r.status,200);assert.deepEqual(r.value.notes,['مدیر: normal note']);assert.deepEqual(r.value.instrumentNotes,['مدیر — important note']);assert.deepEqual(r.value.history.map(x=>x.action),[2,3]);assert.ok(r.value.history[1].details.includes('کشش توسط مدیر'));for(const text of ['MATERIAL_STOCK','CONTRIB','Dimple completed','Shape completed','secret-id'])assert.ok(!JSON.stringify(r.value).includes(text),text);});

test('offline bulk sale preserves profit and currency and divides totals once',()=>{
 const s=fixture();s.snapshot.bowls=[];s.snapshot.workspace.sections.handpans=[];s.snapshot.workspace.sections.assemblies=[];
 for(let i=0;i<2;i++){const bowl={id:id(30+i),code:'SALE-'+i,type:1,hasNotes:true,stage:18,version:'v',instrumentCode:'SALE-'+i,handpanId:id(50+i),materialId:id(5)};s.snapshot.bowls.push(bowl);s.snapshot.workspace.sections.handpans.push({id:id(50+i),serialNumber:bowl.code,assemblyId:id(70+i),stage:18});s.snapshot.workspace.sections.assemblies.push({id:id(70+i),topBowlId:bowl.id,bottomBowlId:id(90+i)});}
 const h=harness(s),rows=h.request('GET','production/warehouse').value;
 assert.equal(rows.length,2);
 const r=h.request('POST','production/sales/bulk',{handpanIds:rows.map(x=>x.id),sale:{price:2000.01,priceCurrency:2,netProfit:100.01,profitCurrency:2,isExportSale:false}});
 assert.equal(r.status,200);assert.equal(s.operations.length,2);assert.equal(Math.round(s.operations.reduce((n,x)=>n+x.body.netProfit,0)*100),10001);assert.equal(Math.round(s.operations.reduce((n,x)=>n+x.body.price,0)*100),200001);assert.ok(s.operations.every(x=>x.body.profitCurrency===2&&x.body.priceCurrency===2));
});
test('offline accounting separates USD from toman and profit profile retains reversals',()=>{
 const s=fixture(),w=s.snapshot.workspace.sections;w.documents=[{id:id(10),type:1,totalAmount:1000,paidAmount:400,currency:1},{id:id(11),type:1,totalAmount:100,paidAmount:20,currency:2}];w.profitEntries=[{id:id(12),userId:id(1),userName:'مدیر',handpanId:id(90),amount:10,currency:1,createdAt:'2026-10-18T10:00:00Z',reversedAt:'2026-10-18T11:00:00Z'}];
 const h=harness(s),summary=h.request('GET','accounting/summary').value;assert.equal(summary.cashIn,400);assert.equal(summary.usdCashIn,20);const members=h.request('GET','profit-sharing/members').value;assert.equal(members.length,1);assert.equal(members[0].toman,0);assert.equal(h.request('GET','profit-sharing/members/'+id(1)).value.length,1);
});

test('profit accounts include zero-balance members and retain deleted-member history with separate currencies',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.users.push({id:id(9),fullName:'عضو بدون فروش',userName:'zero',roles:['Shaper'],isActive:false});w.profitRules=[];
 w.profitEntries=[{userId:id(1),userName:'مدیر',handpanId:id(50),amount:700,currency:1,createdAt:'2026-10-21T12:00:00Z'},{userId:id(1),userName:'مدیر',handpanId:id(50),amount:13,currency:2,createdAt:'2026-10-21T12:00:00Z'},{userId:id(1),userName:'مدیر',handpanId:id(51),amount:999,currency:1,reversedAt:'2026-10-21T13:00:00Z',createdAt:'2026-10-21T11:00:00Z'},{userId:id(8),userName:'عضو حذف‌شده',handpanId:id(52),amount:20,currency:1,createdAt:'2026-10-21T12:00:00Z'}];
 const h=harness(state),r=h.request('GET','profit-sharing/members');assert.equal(r.status,200);assert.equal(r.value.length,3);const owner=r.value.find(x=>x.userId===id(1)),zero=r.value.find(x=>x.userId===id(9));assert.equal(owner.toman,700);assert.equal(owner.usd,13);assert.equal(owner.instruments,1);assert.equal(zero.toman,0);assert.equal(zero.instruments,0);
});
test('ordinary members cannot read any offline profit data even if an old cache contains it',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.users[0].roles=['Shaper'];state.snapshot.users[0].roles=['Shaper'];w.profitRules=[{action:3,percent:7}];w.profitEntries=[{userId:id(1),userName:'خودم',handpanId:id(50),amount:700,currency:1}];
 const h=harness(state);for(const path of ['profit-sharing/me','profit-sharing/members','profit-sharing/members/'+id(1),'profit-sharing/rules']){const r=h.request('GET',path);assert.equal(r.status,409);assert.ok(!JSON.stringify(r.value).includes('700'));}
});
test('missing profit snapshot never masquerades as zero balances',()=>{const h=harness();assert.equal(h.request('GET','profit-sharing/me').status,409);assert.equal(h.request('GET','profit-sharing/members').status,409);});
test('user switches accept the shared boolean API payload and keep offline owner protection',()=>{const state=fixture(),member=id(91);state.snapshot.workspace.sections.users.push({id:member,userName:'member',fullName:'عضو',isActive:true,displayOrder:8});const h=harness(state);assert.equal(h.request('PUT','auth/users/'+member+'/status',false).status,200);assert.equal(h.request('GET','auth/users/'+member).value.isActive,false);assert.equal(h.request('PUT','auth/users/'+member+'/status',true).status,200);assert.equal(h.request('GET','auth/users/'+member).value.isActive,true);assert.equal(h.request('PUT','auth/users/'+id(1)+'/status',false).status,409);});
test('user edit order remains on the selected profile in the offline projection',()=>{const state=fixture(),member=id(92);state.snapshot.workspace.sections.users.push({id:member,userName:'member',fullName:'عضو',isActive:true,displayOrder:8});const h=harness(state);assert.equal(h.request('PUT','auth/users/'+member,{userId:member,userName:'member',fullName:'عضو',roleIds:[],displayOrder:2}).status,200);assert.equal(h.request('GET','auth/users/'+member).value.displayOrder,2);assert.equal(h.request('GET','auth/users/'+id(1)).value.displayOrder,undefined);});
test('personal activity hides all packaging before paging and totals without deleting history',()=>{const state=fixture();state.snapshot.workspace.sections.events=[{id:id(150),userId:id(1),action:6,result:1,eventDate:'2026-10-18T10:00:00Z',description:'Tune completed'},{id:id(151),userId:id(1),action:9,result:1,eventDate:'2026-10-18T11:00:00Z',description:'Packaged'},{id:id(152),userId:id(1),action:9,result:1,eventDate:'2026-10-18T12:00:00Z',description:'export packaging'}];const h=harness(state),r=h.request('GET','me/activity');assert.equal(r.status,200);assert.equal(r.value.total,1);assert.equal(r.value.completed,1);assert.equal(r.value.items.length,1);assert.equal(state.snapshot.workspace.sections.events.length,3);});

test('offline hall account includes cached payments and never queues an unsupported payment',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections,hall='00000000-0000-4000-9000-000000000100';
 w.profitEntries=[{userId:hall,userName:'خدمات سالن',handpanId:id(50),amount:100,currency:2}];w.hallProfitPayments=[{id:id(60),amount:25,currency:2,paidAt:'2026-10-26T10:00:00Z'}];
 const h=harness(state),r=h.request('GET','profit-sharing/members');assert.equal(r.status,200);const account=r.value.find(x=>x.userId===hall);assert.equal(account.usd,100);assert.equal(account.paidUsd,25);assert.equal(account.paidToman,0);
 assert.equal(h.request('GET','profit-sharing/hall/payments').value.length,1);assert.notEqual(h.request('POST','profit-sharing/hall/payments',{id:id(61),amount:25,currency:2}).status,200);assert.equal(state.operations.length,0);
 delete w.hallProfitPayments;assert.notEqual(harness(state).request('GET','profit-sharing/members').status,200);
});
test('warehouse transfer projects country stock, supports return and rejects sold stock atomically',()=>{
 const s=fixture(),w=s.snapshot.workspace.sections,top=s.snapshot.bowls[0];top.stage=18;top.instrumentCode=top.code;top.pairCode='BOTTOM';top.qualityWarehouseId=2;
 s.snapshot.bowls.push({...top,id:id(6),code:'BOTTOM',type:2,pairCode:top.code});w.assemblies=[{id:id(7),topBowlId:top.id,bottomBowlId:id(6)}];w.handpans=[{id:id(8),assemblyId:id(7),stage:18}];w.orders=[{id:id(20),handpanId:id(8),customerName:'امید همدانی',isDraft:false}];
 const h=harness(s);assert.equal(h.request('GET','production/warehouse').value[0].orderCustomerName,'امید همدانی');
 const r=h.request('POST','instrument-warehouses/transfer',{warehouseId:0,exportLocation:5,items:[{handpanId:id(8),expectedVersion:id(9)}]});assert.equal(r.status,200);assert.equal(r.value[0].stage,'ExportWarehouse');assert.equal(h.request('GET','production/warehouse').value.length,0);const stock=h.request('GET','export-warehouse').value;assert.equal(stock.length,1);assert.equal(stock[0].location,5);
 assert.equal(h.request('PUT','export-warehouse/handpan/'+id(8)+'/location',{location:6}).status,200);assert.equal(h.request('GET','export-warehouse').value[0].location,6);
 assert.equal(h.request('PUT','export-warehouse/handpan/'+id(8)+'/location',{location:7}).status,200);assert.equal(h.request('GET','export-warehouse').value[0].location,7);
 assert.equal(h.request('POST','instrument-warehouses/transfer',{warehouseId:0,exportLocation:7,items:[{handpanId:id(8),expectedVersion:id(9)}]}).status,200);assert.equal(h.request('GET','export-warehouse').value[0].location,7);
 assert.equal(h.request('PUT','export-warehouse/handpan/'+id(8)+'/location',{location:8}).status,409);
 assert.equal(h.request('POST','instrument-warehouses/transfer',{warehouseId:3,items:[{handpanId:id(8),expectedVersion:id(9)}]}).status,200);assert.equal(h.request('GET','production/warehouse').value[0].qualityWarehouseId,3);assert.equal(h.request('GET','export-warehouse').value.length,0);
});
test('cached sold instrument wins over stale component warehouse stage',()=>{
 const s=fixture(),w=s.snapshot.workspace.sections,b=s.snapshot.bowls[0];b.stage=18;b.instrumentCode=b.code;w.assemblies=[{id:id(7),topBowlId:b.id}];w.handpans=[{id:id(8),assemblyId:id(7),stage:20}];const h=harness(s);assert.equal(h.request('GET','production/warehouse').value.length,0);assert.equal(h.request('POST','instrument-warehouses/transfer',{warehouseId:2,items:[{handpanId:id(8),expectedVersion:id(9)}]}).status,409);assert.equal(s.operations.length,0);
});

test('export bowl sale keeps price and net profit and splits a batch exactly once',()=>{
 const s=fixture();s.snapshot.bowls[0].stage=22;const first=s.snapshot.bowls[0];s.snapshot.bowls.push({...first,id:id(45),code:'EXPORT-2'});const h=harness(s);
 const result=h.request('POST','export-warehouse/ship',{items:[{id:first.id,itemType:'bowl'},{id:id(45),itemType:'bowl'}],price:100.01,receivedAmount:50.01,netProfit:20.01,priceCurrency:2,profitCurrency:2,isExportSale:true});
 assert.equal(result.status,200);assert.equal(s.operations.length,2);
 for(const [key,total] of [['price',10001],['receivedAmount',5001],['netProfit',2001]])assert.equal(Math.round(s.operations.reduce((sum,row)=>sum+row.body[key],0)*100),total);
 assert.equal(h.request('GET','export-warehouse').value.length,0);assert.equal(h.request('GET','accounting/documents').value.length,2);const sales=h.request('GET','production/sales').value;assert.equal(sales.filter(x=>x.isBowl).length,2);assert.equal(Math.round(sales.reduce((n,x)=>n+x.netProfit,0)*100),2001);
});


test('offline work plans preserve recurring history, one-day exceptions and successive edits across restart',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.workPlans=[];const h=harness(state);
 const save=(date,isException,target,revision=null)=>h.request('PUT','work-plans',{date,isException,users:[{userId:id(1),revision,notes:'کارگاه',tasks:[{key:'3:1',target},{key:'3:2',target:0}]}]});
 assert.equal(save('2026-10-10',false,2).status,200);let person=h.request('GET','work-plans?date=2026-10-18').value.users[0];assert.equal(person.tasks[0].target,2);
 assert.equal(save('2026-10-18',true,4,person.revision).status,200);assert.equal(h.request('GET','work-plans?date=2026-10-18').value.users[0].tasks[0].target,4);assert.equal(h.request('GET','work-plans?date=2026-10-19').value.users[0].tasks[0].target,2);
 const reopened=harness(JSON.parse(JSON.stringify(state))),r=reopened.request('GET','work-plans?date=2026-10-18&recurringOnly=true').value.users[0];assert.equal(r.tasks[0].target,2);assert.equal(reopened.request('GET','work-plans/mine?date=2026-10-18').value.users.length,1);
 assert.equal(save('2026-10-20',false,9,r.revision).status,200);assert.equal(h.request('GET','work-plans?date=2026-10-19').value.users[0].tasks[0].target,2);assert.equal(h.request('GET','work-plans?date=2026-10-20').value.users[0].tasks[0].target,9);
 const count=state.operations.length;assert.equal(save('2026-10-20',false,10,r.revision).status,409);assert.equal(state.operations.length,count);
});
test('work-plan actuals include queued stages but exclude notes, legacy history and Tehran-day boundary',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.workPlans=[{userId:id(1),effectiveDate:'2026-10-10',isException:false,revision:id(77),tasksJson:JSON.stringify([{key:'3:1',label:'شیپ کاسه رو',target:2}]),notes:''}];
 w.events=[['2026-10-17T20:30:00Z','Shape completed'],['2026-10-18T20:30:00Z','Shape completed'],['2026-10-18T12:00:00Z','NOTE: ignore'],['2026-10-18T12:00:00Z','LEGACY_STOCK: old']].map(([eventDate,description],i)=>({id:id(80+i),bowlId:id(3),userId:id(1),action:3,result:1,eventDate,description}));
 state.snapshot.bowls[0].stage=4;const h=harness(state);assert.equal(h.request('POST','bowls/production/VS-001/shape/complete',{duration:2,noteCount:9}).status,200);const task=h.request('GET','work-plans?date=2026-10-18').value.users[0].tasks[0];assert.equal(task.actual,2);assert.equal(task.passed,true);
});
test('legacy import survives restart, keeps historical performers and permits transfer and sale without stock consumption',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.offlineCapabilities=['legacyStock'];w.designTypes=[{id:id(8),name:'طرح قدیمی',isActive:true}];const h=harness(state),before=h.request('GET','materials').value[0].topBowlQuantity;
 const data={registrationId:id(70),code:'OLD-۱',materialId:id(5),scaleId:id(4),topNotes:9,bottomNotes:0,warehouseId:1,exportLocation:7,designTypeId:id(8),designUserId:id(1),shapeUserId:id(1)};
 const result=h.request('POST','legacy-stock',data);assert.equal(result.status,200);assert.equal(h.request('GET','materials').value[0].topBowlQuantity,before);assert.equal(h.request('GET','export-warehouse').value[0].location,7);
 const reopened=harness(JSON.parse(JSON.stringify(state)));assert.equal(reopened.request('GET','legacy-stock').value[0].code,'OLD-1');const passport=reopened.request('GET','bowls/dimpling/OLD-1').value;assert.equal(passport.instrumentNoteCount,9);assert.ok(passport.history.some(e=>e.action===3));assert.equal(passport.designName,'طرح قدیمی');
 assert.equal(reopened.request('POST','export-warehouse/ship',{items:[{id:id(70),itemType:'handpan'}],price:100,netProfit:20,priceCurrency:1,profitCurrency:1}).status,200);assert.equal(reopened.request('GET','export-warehouse').value.length,0);assert.equal(reopened.request('GET','production/sales').value[0].price,100);
});
test('new offline writes require server capability and hall payment IDs are replay-safe',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.profitEntries=[];w.profitRules=[];w.hallProfitPayments=[];const h=harness(state),data={id:id(88),amount:15.25,currency:2};assert.equal(h.request('POST','profit-sharing/hall/payments',data).status,409);assert.equal(state.operations.length,0);
 w.offlineCapabilities=['profitPayments'];h.api.invalidate();assert.equal(h.request('POST','profit-sharing/hall/payments',data).status,200);assert.equal(h.request('POST','profit-sharing/hall/payments',data).status,200);assert.equal(state.operations.length,1);assert.equal(h.request('POST','profit-sharing/hall/payments',{...data,amount:20}).status,409);assert.equal(h.request('GET','profit-sharing/hall/payments').value[0].amount,15.25);
});

test('offline profit-rule edits retain concurrency tokens and reject stale or invalid totals before enqueue',()=>{
 const state=fixture(),w=state.snapshot.workspace.sections;w.offlineCapabilities=['profitRules'];w.profitEntries=[];w.profitRules=[2,3,5,6,7,13,100].map((action,i)=>({action,percent:1,version:id(900+i)}));const h=harness(state),rules=h.request('GET','profit-sharing/rules').value;
 const saved=h.request('PUT','profit-sharing/rules',rules.map(r=>({...r,percent:2})));assert.equal(saved.status,200);assert.equal(state.operations.length,1);assert.ok(saved.value.every(r=>r.version!==rules.find(x=>x.action===r.action).version));
 assert.equal(h.request('PUT','profit-sharing/rules',rules).status,409);assert.equal(h.request('PUT','profit-sharing/rules',saved.value.map(r=>({...r,percent:50}))).status,409);assert.equal(state.operations.length,1);
 const reopened=harness(JSON.parse(JSON.stringify(state)));assert.equal(reopened.request('PUT','profit-sharing/rules',saved.value.map(r=>({...r,percent:3}))).status,200);assert.ok(reopened.request('GET','profit-sharing/rules').value.every(r=>r.percent===3));
});

test('pending legacy passport 0773 opens edit with GUIDs and replays local historical edits',()=>{
 const state=fixture();state.snapshot.workspace.sections.offlineCapabilities=['legacyStock'];const h=harness(state);
 assert.equal(h.request('POST','legacy-stock',{registrationId:id(70),code:'0773',materialId:id(5),scaleId:id(4),topNotes:9,bottomNotes:0,warehouseId:1,shapeUserId:id(1)}).status,200);
 const source=state.operations[0].id,record=h.request('GET','admin-production-edits/0773');assert.equal(record.status,200);
 const shape=record.value.events.find(e=>e.action===3);assert.match(shape.id,/^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/);assert.equal(shape.sourceOperationId,source);
 const r=h.request('PUT','admin-production-edits/0773',{handpanScaleId:id(4),bowlScales:record.value.bowls.map(b=>({bowlId:b.id,scaleId:b.scaleId,noteCount:b.bowlType==='کاسه رو'?10:0})),eventUsers:[{eventId:shape.id,userId:id(1),eventDate:'2026-10-17T10:00:00Z',expectedEventDate:shape.eventDate}]});assert.equal(r.status,200);
 assert.equal(state.operations[1].body.localEventUsers[0].operationId,source);assert.equal(state.operations[1].body.localEventUsers[0].action,3);assert.equal(state.operations[1].body.edit.eventUsers.length,0);
 const reopened=harness(JSON.parse(JSON.stringify(state)));const edit=reopened.request('GET','admin-production-edits/0773').value;
 assert.equal(edit.events.find(e=>e.action===3).eventDate,'2026-10-17T10:00:00Z');assert.equal(edit.bowls.find(b=>b.bowlType==='کاسه رو').noteCount,10);
 assert.equal(state.operations[0].body.workspaceData.topNotes,9); // original upload remains immutable
});
test('warehouse exposes total note counts from cached instrument metadata',()=>{const s=fixture(),b=s.snapshot.bowls[0];b.stage=18;b.instrumentCode='N-12';b.handpanId=id(50);s.snapshot.workspace.sections.assemblies=[{id:id(70),topBowlId:b.id,bottomBowlId:id(71)}];s.snapshot.workspace.sections.handpans=[{id:id(50),assemblyId:id(70),serialNumber:'N-12',stage:18,noteCount:12}];const rows=harness(s).request('GET','production/warehouse').value;assert.equal(rows.length,1);assert.equal(rows[0].noteCount,12);});

test('warehouse preserves top and bottom designs for the inventory detail card',()=>{const s=fixture(),b=s.snapshot.bowls[0];b.stage=18;b.instrumentCode="DESIGN-1";s.snapshot.passports.records=[{code:"DESIGN-1",design:"فول پولیش",bottomDesign:"ساده"}];const row=harness(s).request("GET","production/warehouse").value[0];assert.equal(row.designName,"فول پولیش");assert.equal(row.bottomDesignName,"ساده");assert.equal(row.hasDesign,true);});

test('export inventory shares metadata and confirmed instrument deletion offline',()=>{const s=fixture(),b=s.snapshot.bowls[0];b.stage=22;b.instrumentCode="EXPORT-12";b.packagingExportLocation=3;s.snapshot.workspace.sections.assemblies=[{id:id(70),topBowlId:b.id,bottomBowlId:id(71)}];s.snapshot.workspace.sections.handpans=[{id:id(50),assemblyId:id(70),serialNumber:b.instrumentCode,stage:22,exportWarehouseLocation:3,noteCount:12}];const h=harness(s),rows=h.request('GET','export-warehouse').value;assert.equal(rows.length,1);assert.equal(rows[0].location,3);assert.equal(rows[0].inventory.noteCount,12);assert.equal(h.request('DELETE','production/'+id(50)).status,200);assert.equal(h.request('GET','export-warehouse').value.length,0);});

test('production tabs count and sort work before warehouse entry',()=>{
 const state=fixture();
 const add=(code,stage,instrumentCode)=>state.snapshot.bowls.push({
  ...state.snapshot.bowls[0],id:id(state.snapshot.bowls.length+20),code,stage,instrumentCode
 });
 add('ZZ-FINISHED',18);
 add('ZZ-EXPORT',22);
 add('ZZ-SOLD',20);
 add('ZZ-REJECTED',19);
 add('TS-003',21);
 add('AA-TOP',12,'AA-002');
 add('BB-TOP',16,'BB-001');
 add('ZZ-TOP',22,'ZZ-004');
 const h=harness(state);
 const page=h.request('GET','bowls?productionOnly=true&pageSize=1').value;
 assert.equal(page.totalItems,2);
 assert.deepEqual(page.items.map(x=>x.productionCode),['VS-001']);
 assert.deepEqual(h.request('GET','bowls?productionOnly=true&pageSize=1&page=2').value.items.map(x=>x.productionCode),['TS-003']);
 assert.deepEqual(h.request('GET','handpans').value.map(x=>x.serialNumber),['BB-001','AA-002']);
});

test('opening-stock imports remain in inventory but stay out of daily, monthly and production totals',()=>{
 const state=fixture(),snapshot=state.snapshot,w=snapshot.workspace.sections,day='2026-10-18T10:00:00Z';
 const add=(i,code)=>{
  const [bowlId,handpanId,assemblyId]=[id(30+i),id(50+i),id(70+i)];
  const bowl={id:bowlId,code,type:1,hasNotes:true,stage:18,version:'v',instrumentCode:code,handpanId,materialId:id(5)};
  snapshot.bowls.push(bowl);
  w.bowls.push(bowl);
  w.handpans.push({id:handpanId,serialNumber:code,assemblyId,stage:18});
  w.assemblies.push({id:assemblyId,topBowlId:bowlId});
  return {bowlId,handpanId};
 };
 const old=add(0,'OPENING-STOCK'),current=add(1,'NEW-PRODUCTION');
 const event=(i,ids,action,description,eventDate=day)=>({id:id(i),...ids,action,description,eventDate,result:1,userId:id(1)});
 w.events=[
  event(80,{handpanId:old.handpanId},1,'LEGACY_STOCK:IMPORT:historical','2026-08-18T10:00:00Z'),
  event(81,old,6,'LEGACY_STOCK:historical tune'),
  event(82,{handpanId:old.handpanId},7,'LEGACY_STOCK:historical fine tune'),
  event(83,{handpanId:old.handpanId},9,'Later packaging'),
  event(84,{handpanId:current.handpanId},9,'Packaging completed'),
  event(85,current,6,'Current tune'),
  event(86,{bowlId:old.bowlId},12,'EXPORT_SALE:later movement')
 ];
 const h=harness(state);
 const dashboard=h.request('GET','production/dashboard').value;
 for(const rows of [dashboard.dailyUserOperations,dashboard.monthlyUserOperations]){
  assert.equal(rows.filter(x=>x.operation==='تیون کاسه رو').reduce((n,x)=>n+x.count,0),1);
  assert.ok(!rows.some(x=>x.operation==='فاین تیون'));
 }
 assert.deepEqual(dashboard.queues.find(x=>x.stage==='ورودی انبار این ماه').codes,['NEW-PRODUCTION']);
 const performance=h.request('GET','production/report?userId='+id(1)).value;
 assert.deepEqual(performance.activities.filter(x=>x.action===6).map(x=>x.id),[id(85)]);
 assert.ok(!performance.activities.some(x=>x.action===7));
 assert.equal(performance.trend.at(-1).count,4);
 const production=h.request('GET','management-reports/production').value;
 assert.equal(production.currentMonthHandpanCount,1);
 assert.equal(production.totalBowlCount,1);
 assert.equal(production.exportBowlCount,0);
 assert.equal(h.request('GET','materials').value[0].topBowlQuantity,2);
 const inventory=h.request('GET','production/warehouse').value;
 assert.ok(inventory.some(x=>x.serialNumber==='OPENING-STOCK'));
});

test('daily dashboard reports separate bake sides and fine-tuned instrument codes',()=>{
 const state=fixture(),snapshot=state.snapshot,w=snapshot.workspace.sections;
 const top=snapshot.bowls[0],bottom={...top,id:id(31),code:'BOTTOM-31',type:2};
 snapshot.bowls.push(bottom);
 w.handpans.push({id:id(50),serialNumber:'HP-50'});
 const event=(n,action,ids)=>({
  id:id(n),action,...ids,userId:id(1),result:1,eventDate:'2026-10-18T10:00:00Z',description:'Completed'
 });
 w.events=[
  event(80,4,{bowlId:top.id}),
  event(81,4,{bowlId:bottom.id}),
  event(82,7,{handpanId:id(50),bowlId:top.id})
 ];
 const {dailyUserOperations,monthlyUserOperations}=harness(state).request('GET','production/dashboard').value;
 const daily=Object.fromEntries(dailyUserOperations.map(row=>[row.operation,[row.count,row.codes]]));
 assert.deepEqual(daily,{
  'پخت کاسه رو':[1,[top.code]],
  'پخت کاسه زیر':[1,[bottom.code]],
  'فاین تیون':[1,['HP-50']]
 });
 assert.equal(monthlyUserOperations.find(row=>row.operation==='پخت').count,2);
});

test('offline daily dashboard opens a historical Persian month and uses its actual weekday',()=>{
 const state=fixture(),day='2026-09-01T10:00:00Z',bowl=state.snapshot.bowls[0];
 state.snapshot.workspace.sections.events=[
  {id:id(88),bowlId:bowl.id,action:4,result:1,userId:id(1),eventDate:day,description:'Completed'}
 ];
 const h=harness(state);
 const daily=h.request('GET','production/dashboard?section=daily&date=2026-09-01').value;
 assert.deepEqual([daily.persianYear,daily.persianMonth,daily.selectedPersianDay,daily.firstDayOffset],[1405,6,10,1]);
 assert.deepEqual(daily.dailyUserOperations[0].codes,[bowl.code]);
 assert.equal(h.request('GET','production/dashboard?date=2026-09-01').value.persianMonth,7);
});


test('daily calendar separates completed fine tune after a rejected QC across days',()=>{
 const s=fixture(),w=s.snapshot.workspace.sections,handpanId=id(50),normal=id(51);
 w.handpans=[{id:handpanId,serialNumber:'HP-50'},{id:normal,serialNumber:'HP-51'}];
 const e=(n,h,action,result,eventDate)=>({id:id(n),handpanId:h,userId:id(1),action,result,eventDate,description:'Recorded'});
 w.events=[
  e(80,handpanId,8,3,'2026-10-17T10:00:00Z'),
  e(81,handpanId,7,1,'2026-10-18T09:00:00Z'),
  e(82,handpanId,15,1,'2026-10-18T10:00:00Z'),
  e(83,normal,8,1,'2026-10-18T08:00:00Z'),
  e(84,normal,7,1,'2026-10-18T11:00:00Z')
 ];
 const {dailyUserOperations,monthlyUserOperations}=harness(s).request('GET','production/dashboard?section=daily').value;
 const returned=dailyUserOperations.find(row=>row.operation==='فاین تیون مجدد');
 assert.equal(returned.count,2);
 assert.deepEqual(returned.codes,['HP-50','HP-50']);
 assert.equal(dailyUserOperations.find(row=>row.operation==='فاین تیون').count,1);
 assert.equal(monthlyUserOperations.find(row=>row.operation==='فاین تیون').count,1);
});


test('assembled passport exposes a separate timestamp for each bowl',()=>{
 const s=fixture(),w=s.snapshot.workspace.sections,top=s.snapshot.bowls[0];
 const bottom={...top,id:id(30),code:'BOTTOM',type:2,hasNotes:false,pairCode:top.code};
 top.instrumentCode='HP-50';
 top.pairCode=bottom.code;
 s.snapshot.bowls.push(bottom);
 w.assemblies=[{id:id(70),topBowlId:top.id,bottomBowlId:bottom.id}];
 w.handpans=[{id:id(50),serialNumber:'HP-50',assemblyId:id(70)}];
 const event=(n,bowl,eventDate)=>({id:id(n),bowlId:bowl.id,userId:id(1),action:4,result:1,eventDate,description:'Baked'});
 w.events=[event(80,top,'2026-10-17T08:20:00Z'),event(81,bottom,'2026-10-18T10:42:00Z')];
 const response=harness(s).request('GET','bowls/dimpling/VS-001');
 assert.equal(response.status,200);
 const parts=response.value.history.find(row=>row.action===4).bowlPerformers;
 assert.deepEqual(parts.map(({label,performedAt})=>[label,performedAt]),[
  ['پخت کاسه رو','2026-10-17T08:20:00Z'],
  ['پخت کاسه زیر','2026-10-18T10:42:00Z']
 ]);
});

test('offline approved passport preserves the original fine tuner and only the latest QC approval',()=>{
 const s=fixture(),w=s.snapshot.workspace.sections,top=s.snapshot.bowls[0],handpanId=id(50);
 const bottom={...top,id:id(30),code:'BOTTOM',type:2,hasNotes:false,pairCode:top.code,instrumentCode:'HP-50',stage:16};
 Object.assign(top,{instrumentCode:'HP-50',pairCode:bottom.code,stage:16});
 s.snapshot.bowls.push(bottom);
 w.assemblies=[{id:id(70),topBowlId:top.id,bottomBowlId:bottom.id}];
 w.handpans=[{id:handpanId,serialNumber:'HP-50',assemblyId:id(70)}];
 const event=(n,hour,action,result,userId)=>({id:id(n),handpanId,action,result,userId,eventDate:'2026-10-18T'+hour+':00:00Z',description:'Recorded'});
 w.events=[event(80,'08',7,1,id(1)),event(81,'09',8,3,id(2)),event(82,'10',7,1,id(2)),event(83,'11',15,1,id(2)),event(84,'12',8,1,id(1))];
 const response=harness(s).request('GET','bowls/dimpling/VS-001');
 assert.equal(response.status,200);
 const timeline=response.value.history.filter(e=>[7,8,15].includes(e.action));
 assert.deepEqual(timeline.map(e=>[e.action,e.performedAt,e.details]),[
  [7,'2026-10-18T08:00:00Z',''],[8,'2026-10-18T12:00:00Z','']
 ]);
});
