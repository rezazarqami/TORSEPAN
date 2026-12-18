const assert=require('node:assert/strict');
const model=require('./app/src/main/assets/offline/model.js');
const snapshot={bowls:[{code:'855',type:1,hasNotes:true,stage:2,version:'top'},{code:'196',type:2,hasNotes:false,stage:2,version:'bottom'}],users:[{id:'a',roles:['Administrator']},{id:'t',roles:['Tuner']},{id:'s',roles:['Shaper']}],scales:[{id:'normal',usage:7},{id:'custom',usage:56}]};
const row=(code,action,extra={})=>({state:'pending',body:{code,action,approved:true,...extra}});
let queue=[row('855','dimple',{scaleId:'normal'}),row('855','shape'),row('855','bake'),row('855','tune'),row('196','dimple',{scaleId:'normal'}),row('196','shape'),row('196','bake')];
let projected=model.project(snapshot,queue);assert.equal(projected[1].stage,10);assert.equal(projected[0].stage,10);assert.equal(snapshot.bowls[0].stage,2);
queue.push(row('855','glue',{pairCode:'196',scaleId:'normal'}),row('196','release'),row('855','finalTune'),row('196','qc'));
projected=model.project(snapshot,queue);assert.equal(projected[0].stage,16);assert.equal(projected[1].stage,16);assert.equal(projected[1].instrumentCode,'855');assert.equal(projected[0].localHistory.length,8);
queue.push(row('855','qc',{approved:false}));projected=model.project(snapshot,queue);assert.equal(projected[0].stage,12);assert.equal(projected[1].stage,12);
assert.deepEqual(model.performers(snapshot,'tune').map(x=>x.id),['a','t']);assert.deepEqual(model.performers(snapshot,'dimple').map(x=>x.id),['a','s']);
assert.deepEqual(model.scales(snapshot,{type:1,isCustom:true},'shape',false).map(x=>x.id),['normal','custom']);assert.equal(model.scales(snapshot,{type:1},'dimple',true).length,0);
const shaped=model.project(snapshot,[row('855','dimple',{scaleId:'old'}),row('855','shape',{scaleId:'normal',noteCount:9}),row('196','shape',{noteCount:3})]);
assert.equal(shaped[0].scaleId,'normal');assert.equal(shaped[0].noteCount,9);assert.equal(shaped[1].noteCount,3);assert.equal(shaped[1].scaleId,null);
assert.equal(model.project(snapshot,[row('855','dimple',{scaleId:'old'})])[0].scaleId,undefined);
assert.equal(model.normalize(' ss-۰۰۹۰ '),'SS-0090');
console.log('PASS offline projection, paired stage chain, QC rejection, roles, scale flags and Persian code lookup');
const workspace=require('./app/src/main/assets/offline/workspace.js');
const payrollSnapshot={ownerId:'a',bowls:[{id:'top',code:'P1',type:1,isCustom:false,scaleId:'scale',stage:18},{id:'bottom',code:'P2',type:2,stage:18}],scales:[],workspace:{sections:{users:[{id:'a',fullName:'Admin'}],bowls:[{id:'top',materialId:'steel'},{id:'bottom',materialId:'steel'}],assemblies:[{id:'assembly',topBowlId:'top',bottomBowlId:'bottom'}],handpans:[{id:'instrument',assemblyId:'assembly',serialNumber:'P1'}],events:[{id:'dimple',bowlId:'top',userId:'a',action:2,result:1,eventDate:'2026-10-10T10:00:00Z',description:''},{id:'pack',handpanId:'instrument',userId:'a',action:9,result:1,eventDate:'2026-10-12T10:00:00Z',description:''}],rates:[{id:'rate',action:2,materialId:'steel',bowlType:1,scaleId:null,isExport:false,isCustom:false,amount:100}],designTypes:[],payments:[]}}};
let sections=workspace.project(payrollSnapshot,[]),calc=workspace.payroll(sections,payrollSnapshot,[],{from:'2026-10-12T00:00:00Z',to:'2026-10-12T00:00:00Z'});assert.equal(calc.total,100);assert.deepEqual(calc.ids,['instrument']);
sections.payments.push({handpanIdsJson:'["instrument"]'});assert.equal(workspace.payroll(sections,payrollSnapshot,[],{from:'2026-10-12T00:00:00Z',to:'2026-10-12T00:00:00Z'}).total,0);
assert.equal(payrollSnapshot.workspace.sections.payments.length,0,'projection must not mutate the durable snapshot');
console.log('PASS offline payroll warehouse period, prior payments and immutable snapshot projection');
const qcSections = workspace.project(payrollSnapshot, []);
qcSections.rates.push({action:8,isExport:false,isCustom:false,amount:250});
qcSections.events.push(
 {id:'qc-pass',handpanId:'instrument',userId:'a',action:8,result:1,eventDate:'2026-10-11T10:00:00Z',description:''},
 {id:'qc-reject',handpanId:'instrument',userId:'a',action:8,result:3,eventDate:'2026-10-10T10:00:00Z',description:''}
);
const qcPayroll = workspace.payroll(qcSections,payrollSnapshot,[],{from:'2026-10-12',to:'2026-10-12'});
assert.equal(qcPayroll.lines.find(line=>line.action===8).count,1);
assert.equal(qcPayroll.total,350);
console.log('PASS offline payroll pays approved QC and excludes rejected QC');
qcSections.users[0].fullName = 'آبتین ترسه';
assert.equal(workspace.payroll(qcSections,payrollSnapshot,[],{from:'2026-10-12',to:'2026-10-12'}).total,0);
console.log('PASS offline payroll excludes the workshop manager');

let quality=JSON.parse(JSON.stringify(snapshot));quality.bowls[0].stage=14;quality.bowls[0].pairCode='196';quality.bowls[0].instrumentCode='855';quality.bowls[1].pairCode='855';quality.bowls[1].instrumentCode='855';
let tierRows=[row('855','qc',{qualityWarehouseId:3})];let tierView=model.project(quality,tierRows);assert.equal(tierView[0].qualityWarehouseId,3);assert.equal(tierView[1].qualityWarehouseId,3);tierRows.push(row('855','packaging'),row('196','warehouseTransfer',{qualityWarehouseId:2}));tierView=model.project(quality,tierRows);assert.equal(tierView[0].stage,18);assert.equal(tierView[1].qualityWarehouseId,2);assert.equal(quality.bowls[0].stage,14);console.log('PASS QC tier, paired instrument transfer and stock-stage preservation');

let exportView=model.project(quality,[row('855','qc',{exportLocation:2}),row('196','packaging')]);assert.equal(exportView[0].stage,22);assert.equal(exportView[1].packagingExportLocation,2);assert.equal(quality.bowls[0].packagingExportLocation,undefined);console.log('PASS offline QC destination survives paired packaging without repeated selection');
const counted=JSON.parse(JSON.stringify(snapshot));Object.assign(counted.bowls[0],{stage:10,noteCount:10});Object.assign(counted.bowls[1],{stage:10,noteCount:8,hasNotes:true});
let countedView=model.project(counted,[row('855','glue',{pairCode:'196',scaleId:'normal'})]);assert.equal(countedView[0].instrumentNoteCount,18);assert.equal(countedView[1].instrumentNoteCount,18);
counted.bowls[0].noteCount=9;counted.bowls[1].hasNotes=false;counted.bowls[1].noteCount=null;assert.equal(model.project(counted,[row('855','glue',{pairCode:'196',scaleId:'normal'})])[0].instrumentNoteCount,9);
counted.bowls[1].hasNotes=true;assert.equal(model.project(counted,[row('855','glue',{pairCode:'196',scaleId:'normal'})])[0].instrumentNoteCount,null);
const tierSnapshot=JSON.parse(JSON.stringify(payrollSnapshot));tierSnapshot.bowls[0].noteCount=12;tierSnapshot.workspace.sections.scales=[{id:'old12',canonicalScaleId:'scale',legacyNoteCount:12}];tierSnapshot.workspace.sections.rates.push({id:'tier12',action:2,materialId:'steel',bowlType:1,scaleId:'old12',isExport:false,isCustom:false,amount:200});
let tierSections=workspace.project(tierSnapshot,[]);assert.equal(workspace.payroll(tierSections,tierSnapshot,[],{from:'2026-10-12T00:00:00Z',to:'2026-10-12T00:00:00Z'}).total,200);
tierSnapshot.bowls[0].noteCount=14;tierSections=workspace.project(tierSnapshot,[]);assert.equal(workspace.payroll(tierSections,tierSnapshot,[],{from:'2026-10-12T00:00:00Z',to:'2026-10-12T00:00:00Z'}).total,100);
console.log('PASS offline glue totals, plain-zero/unknown counts and historical rate-tier matching');
const historic=JSON.parse(JSON.stringify(tierSnapshot));historic.bowls[0].noteCount=12;historic.bowls[0].legacyScaleId='old12';historic.workspace.sections.rates=historic.workspace.sections.rates.filter(r=>r.id!=='tier12');historic.workspace.sections.rates.push({id:'new-base',action:2,materialId:'steel',bowlType:1,scaleId:'scale',isExport:false,isCustom:false,amount:300});
assert.equal(workspace.payroll(workspace.project(historic,[]),historic,[],{from:'2026-10-12T00:00:00Z',to:'2026-10-12T00:00:00Z'}).total,100,'old production retains the prior fallback rate instead of adopting a new canonical-family rate');
console.log('PASS historical payroll fallback remains unchanged after family normalization');
