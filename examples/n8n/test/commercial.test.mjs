import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createHmac } from 'node:crypto';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const AsyncFunction = Object.getPrototypeOf(async function(){}).constructor;
const files = ['sellf-ksef', 'sellf-ksef-PL', 'woocommerce-ksef', 'woocommerce-ksef-PL'];
const load = f => JSON.parse(readFileSync(new URL(`../${f}.json`, import.meta.url)));
const config = {webhookSecret:'secret', defaultVatRate:23, sellerNip:'123', sellerCity:'Warszawa'};
const woo = {id:123, number:'custom', currency:'PLN', meta_data:[{key:'billing_nip',value:'5260250995'}], billing:{}, line_items:[{name:'Discounted item',quantity:3,subtotal:'15.00',total:'10.00',total_tax:'2.30'}], shipping_lines:[{method_title:'Shipping',total:'5.00',total_tax:'1.15'}], fee_lines:[{name:'Fee',total:'2.00',total_tax:'0.46'}]};
async function run(d,name,json,{sd={},raw,refs={},env={},configuration=config,logs=[],runIndex=0}={}) {
 const n=d.nodes.find(n=>n.name===name);
 assert.ok(n, `node ${name} exists`);
 const lookup = name => ({first:()=>({json:name==='Configuration (EDIT ME)'?configuration:refs[name]}),item:{json:refs[name]}});
 const fn = new AsyncFunction('$input','$json','$getWorkflowStaticData','$','$env','require','Buffer','Date','$runIndex','console',n.parameters.jsCode);
 class FixedDate extends Date { constructor(...args){super(...(args.length?args:['2026-01-01T00:00:00Z']));} static now(){return 1767225600000;} }
 return (await fn.call({helpers:{getBinaryDataBuffer:async()=>{if(!raw) throw Error('missing raw');return raw;}}},{first:()=>({json,binary:raw?{data:{data:raw.toString('base64')}}:undefined})},json,scope=>{assert.equal(scope,'global');return sd;},lookup,env===null?new Proxy({}, {get(){throw Error('env access blocked');}}):{SELLF_WEBHOOK_SECRET:'secret',WOO_WEBHOOK_SECRET:'secret',...env},require,Buffer,FixedDate,runIndex,{warn:message=>logs.push(message)}))[0]?.json;
}
for(const f of files){
 const d=load(f), sellf=f.startsWith('sellf');
 test(`${f}: malformed signatures deny without exception`,async()=>{
  const headers=sellf?{'x-sellf-signature':`t=1767225600,v1=${'z'.repeat(64)}`}:{'x-wc-webhook-signature':'!'.repeat(44)};
  assert.equal((await run(d,'Verify Signature',{headers},{raw:Buffer.from('{}')})).valid,false);
  assert.equal(d.nodes.find(n=>n.name==='Respond Unauthorized').parameters.options.responseCode,401);
 });
 test(`${f}: exact binary helper required, valid and tampered signatures`,async()=>{
  const raw=Buffer.from('{ "test": true }'); const t='1767225600';
  const sig=createHmac('sha256','secret').update(sellf?Buffer.concat([Buffer.from(t+'.'),raw]):raw).digest(sellf?'hex':'base64');
  const headers=sellf?{'x-sellf-signature':`t=${t},v1=${sig}`}:{'x-wc-webhook-signature':sig};
  assert.equal((await run(d,'Verify Signature',{headers,body:{test:true}},{raw})).valid,true);
  assert.equal((await run(d,'Verify Signature',{headers,body:{test:true}})).valid,false);
  assert.equal((await run(d,'Verify Signature',{headers},{raw:Buffer.from('{}')})).valid,false);
 });
 test(`${f}: gateway key outside Set and send has no automatic retry`,()=>{
  const assignments=d.nodes.find(n=>n.type.endsWith('.set')).parameters.assignments.assignments;
  assert.ok(!assignments.some(a=>a.name==='gatewayApiKey'));
  const send=d.nodes.find(n=>n.name==='Send to KSeF Gateway');
  assert.equal(send.parameters.genericAuthType,'httpHeaderAuth');assert.notEqual(send.retryOnFail,true);
 });
 test(`${f}: duplicate delivery never reaches a second POST`,async()=>{
  // Execute the state gate twice against the same persisted workflow data.
  const sd={};let posts=0;
  // Old workflow has no gate: its existing payload goes straight to the POST.
  for(let i=0;i<2;i++){
   const payload={invoice:{invoiceNumber:'ORDER/123'},eventKey:'order:123'};
   const gated=d.nodes.some(n=>n.name==='Reserve Invoice')?await run(d,'Reserve Invoice',payload,{sd}):payload;
   if(!gated.duplicate) posts++;
  }
  assert.equal(posts,1);
 });
 test(`${f}: amounts and full identifiers`,async()=>{
  if(sellf){
   const p=await run(d,'Build KSeF Payload',{sessionId:'cs_full_1234',amount:123,productName:'Product',invoiceNip:'5260250995'});
   const invoice=p.invoice || p;
   assert.equal(invoice.items[0].unitPrice,100);assert.ok(invoice.invoiceNumber.includes('cs_full_1234'));
  }else{
   const p=await run(d,'Transform to KSeF',{body:woo});
   assert.equal(Math.round(p.invoice.items[0].unitPrice*p.invoice.items[0].quantity*100),1000);
   assert.equal(p.invoice.items.length,3);
   assert.equal(p.invoice.items.reduce((s,i)=>s+Math.round(i.unitPrice*i.quantity*100),0),1700);
   assert.equal(p.invoice.invoiceNumber,'WOO/123');
  }
 });
 test(`${f}: JSON graph references and IDs are unique`,()=>{
  for(const key of ['id','name']) assert.equal(new Set(d.nodes.map(n=>n[key])).size,d.nodes.length);
  for(const [source,ports] of Object.entries(d.connections)){
   assert.ok(d.nodes.some(n=>n.name===source));
   for(const edge of ports.main.flat()) assert.ok(d.nodes.some(n=>n.name===edge.node),edge.node);
  }
 });
}

for (const f of files) {
 const d=load(f);
 test(`${f}: bounded safe retries, ambiguous responses never retry`, async()=>{
  for(const [response,expected,retry] of [
   [{statusCode:200,body:{success:true,data:{ksefNumber:'KSEF-123'}}},'sent',false],
   [{statusCode:429,headers:{'retry-after':'7'},body:{}},'in_progress',true],
   [{statusCode:429,headers:{'retry-after':'Thu, 01 Jan 2026 00:00:09 GMT'},body:{}},'in_progress',true],
   [{statusCode:503,body:'<!doctype html><html>Proxy unavailable</html>'},'in_progress',true],
   [{statusCode:503,body:{error:'KSeF circuit open'}},'uncertain',false],
   [{statusCode:429,body:{}},'uncertain',false],
   [{statusCode:429,headers:{'retry-after':'301'}},'uncertain',false],
   [{statusCode:502,body:{}},'uncertain',false],
   [{error:'socket timeout'},'uncertain',false],
   [{statusCode:200,body:{}},'uncertain',false],
  ]) {
   const sd={invoices:[{key:'order:123',status:'in_progress'}]};
   const result=await run(d,'Record Send Result',response,{sd,refs:{'Reserve Invoice':{eventKey:'order:123'}}});
   assert.equal(!!result.retry,retry); assert.equal(sd.invoices[0].status,expected);
   if(retry) assert.ok(result.delay>=1 && result.delay<=300);
  }
  const sd={invoices:[{key:'order:123',status:'in_progress'}]};
  const result=await run(d,'Record Send Result',{statusCode:429,headers:{'retry-after':'1'}},{sd,refs:{'Reserve Invoice':{eventKey:'order:123'}},runIndex:2});
  assert.equal(result.status,'not_accepted');assert.equal(!!result.retry,false);
 });
 test(`${f}: completed/uncertain IDs persist across reload; capacity preserves unresolved sends`,async()=>{
  for(const status of ['sent','uncertain','in_progress','not_accepted']) {
   const sd=JSON.parse(JSON.stringify({invoices:[{key:'order:123',status}]}));
   const p=await run(d,'Reserve Invoice',{eventKey:'order:123'},{sd});
   assert.equal(p.duplicate,true);assert.equal(p.status,status);assert.equal(p.send,undefined);
  }
  const sd={invoices:Array.from({length:1000},(_,i)=>({key:String(i),status:'uncertain'}))};
  const p=await run(d,'Reserve Invoice',{eventKey:'new'},{sd});
  assert.match(p.error,/capacity/);assert.equal(sd.invoices.length,1000);
  sd.invoices[50].status='sent';
  assert.equal((await run(d,'Reserve Invoice',{eventKey:'new'},{sd})).send,true);
  assert.equal(sd.invoices.length,1000);assert.ok(sd.invoices.some(e=>e.key==='new'));
 });
 test(`${f}: health loop stops after budget and cannot send when unhealthy`,async()=>{
  assert.deepEqual(await run(d,'Check Health',{status:'ok'}),{ready:true,again:false});
  assert.deepEqual(await run(d,'Check Health',{}, {runIndex:0}),{ready:false,again:true});
  assert.deepEqual(await run(d,'Check Health',{}, {runIndex:8}),{ready:false,again:false});
  assert.equal(d.connections['Gateway Ready?'].main[0][0].node,'Send to KSeF Gateway');
  assert.equal(d.connections['Gateway Ready?'].main[1][0].node,'Wake Again?');
  assert.equal(d.connections['Wake Again?'].main[1][0].node,'Wake Failed');
 });
 test(`${f}: no early acknowledgement; duplicate branch bypasses HTTP`,()=>{
  assert.equal(d.connections['Send Invoice?'].main[1][0].node,'Respond OK');
  assert.equal(d.connections['Reserve Invoice'].main[0][0].node,'Send Invoice?');
  assert.equal(d.connections['Signature Valid?'].main[0][0].node,f.startsWith('sellf')?'Is Purchase?':'Transform to KSeF');
  assert.equal(d.connections['Respond OK'],undefined);
 });
}
for(const prefix of ['sellf','woocommerce']) test(`${prefix}: PL/EN logic parity`,()=>{
 const logic=d=>({settings:d.settings,connections:d.connections,nodes:d.nodes.filter(n=>!n.type.endsWith('.stickyNote'))});
 assert.deepEqual(logic(load(`${prefix}-ksef`)),logic(load(`${prefix}-ksef-PL`)));
});

for(const f of files) {
 const d=load(f),sellf=f.startsWith('sellf');
 test(`${f}: no raw bytes, missing secret, malformed JSON and stale timestamps deny`,async()=>{
  const signature=raw=>{
   const hash=createHmac('sha256','secret').update(sellf?Buffer.concat([Buffer.from('1767225600.'),raw]):raw).digest(sellf?'hex':'base64');
   return sellf?{'x-sellf-signature':`t=1767225600,v1=${hash}`}:{'x-wc-webhook-signature':hash};
  };
  const raw=Buffer.from('{}');
  assert.equal((await run(d,'Verify Signature',{headers:signature(raw),body:{}})).valid,false);
  assert.equal((await run(d,'Verify Signature',{headers:signature(raw)},{raw,configuration:{...config,webhookSecret:''},env:{[sellf?'SELLF_WEBHOOK_SECRET':'WOO_WEBHOOK_SECRET']:''}})).valid,false);
  const invalid=Buffer.from('{');
  assert.equal((await run(d,'Verify Signature',{headers:signature(invalid)},{raw:invalid})).valid,false);
  if(sellf) assert.equal((await run(d,'Verify Signature',{headers:{'x-sellf-signature':`t=0,v1=${'a'.repeat(64)}`}},{raw})).valid,false);
 });
 test(`${f}: execute send graph twice, with mocked HTTP and persisted state`,async()=>{
  const sd={};let posts=0;
  async function execute(){
   let name='Reserve Invoice',json={eventKey:'order:123',invoice:{invoiceNumber:'ORDER/123'}};
   const refs={},visits={};
   for(let step=0;step<50;step++) {
    const node=d.nodes.find(n=>n.name===name);assert.ok(node,name);
    const runIndex=visits[name]||0;visits[name]=runIndex+1;
    let output=0;
    if(node.type.endsWith('.code')) json=await run(d,name,json,{sd,refs,runIndex});
    else if(node.type.endsWith('.if')) {
     const expr=node.parameters.conditions.conditions[0].leftValue.slice(3,-2).trim();
     output=new Function('$json',`return (${expr})`)(json)?0:1;
    } else if(name==='Wake Gateway') json={status:'ok'};
    else if(name==='Send to KSeF Gateway') {posts++;json={statusCode:200,body:{success:true,data:{ksefNumber:'KSEF-123'}}};}
    else if(node.type.endsWith('.respondToWebhook')) return json;
    else assert.fail(`Unexpected node ${name}`);
    refs[name]=json;
    const next=d.connections[name]?.main[output]?.[0]?.node;
    assert.ok(next,`${name} has next node`);name=next;
   }
   assert.fail('graph did not terminate');
  }
  assert.equal((await execute()).ksefNumber,'KSEF-123');
  // Simulate persistence/reload, retaining the same mutable scope object.
  Object.assign(sd,JSON.parse(JSON.stringify(sd)));
  assert.equal((await execute()).duplicate,true);assert.equal(posts,1);
 });
}
for(const f of ['sellf-ksef','sellf-ksef-PL']) test(`${f}: skipped webhook reaches a response output`,()=>{
 const d=load(f);
 for(const name of ['Is Purchase?','Needs Invoice?']) {
  const node=d.nodes.find(n=>n.name===name);
  assert.equal(node.parameters.options.fallbackOutput,'extra');
  assert.equal(d.connections[name].main[1][0].node,'Respond Skipped');
 }
});

for(const f of files) {
 const d=load(f),sellf=f.startsWith('sellf'),envName=sellf?'SELLF_WEBHOOK_SECRET':'WOO_WEBHOOK_SECRET';
 const signed=(secret,body={})=>{
  const raw=Buffer.from(JSON.stringify(body));
  const sig=createHmac('sha256',secret).update(sellf?Buffer.concat([Buffer.from('1767225600.'),raw]):raw).digest(sellf?'hex':'base64');
  return {raw,headers:sellf?{'x-sellf-signature':`t=1767225600,v1=${sig}`}:{'x-wc-webhook-signature':sig}};
 };
 for(const [mode,env] of [['blocked',null],['undefined',{[envName]:undefined}],['empty',{[envName]:''}]]) {
  test(`${f}: ${mode} env falls back to Configuration`,async()=>{
   const {raw,headers}=signed('configuration-secret');
   const result=await run(d,'Verify Signature',{headers},{raw,env,configuration:{...config,webhookSecret:'configuration-secret'}});
   assert.equal(result.valid,true);
   assert.deepEqual(result,{valid:true,body:{}});
  });
 }
 test(`${f}: env takes precedence over Configuration`,async()=>{
  for(const [secret,expected] of [['env-secret',true],['configuration-secret',false]]) {
   const {raw,headers}=signed(secret);
   assert.equal((await run(d,'Verify Signature',{headers},{raw,env:{[envName]:'env-secret'},configuration:{...config,webhookSecret:'configuration-secret'}})).valid,expected);
  }
 });
 test(`${f}: empty, missing and placeholder secrets deny and log without exposing values`,async()=>{
  for(const secret of ['',undefined,'   ','your-webhook-secret']) {
   for(const env of [null,{[envName]:secret}]) {
    const logs=[],{raw,headers}=signed(secret||'unused');
    assert.equal((await run(d,'Verify Signature',{headers},{raw,env,configuration:{...config,webhookSecret:secret},logs})).valid,false);
    assert.match(logs.join('\n'),/webhook secret.*missing|webhook secret.*placeholder/i);
    if(secret?.trim()) assert.ok(!logs.join('\n').includes(secret));
   }
  }
 });
 test(`${f}: execution saving disabled and Configuration fallback is explicit`,()=>{
  for(const key of ['saveDataSuccessExecution','saveDataErrorExecution']) assert.equal(d.settings[key],'none');
  for(const key of ['saveManualExecutions','saveExecutionProgress']) assert.equal(d.settings[key],false);
  const a=d.nodes.find(n=>n.name==='Configuration (EDIT ME)').parameters.assignments.assignments;
  assert.equal(a.find(a=>a.name==='webhookSecret')?.value,'your-webhook-secret');
  const notes=d.nodes.filter(n=>n.type.endsWith('.stickyNote')).map(n=>n.parameters.content).join('\n');
  assert.match(notes,/N8N_BLOCK_ENV_ACCESS_IN_NODE=false/);
  assert.match(notes,/webhookSecret/);
  assert.match(notes,f.endsWith('-PL')?/nie udostępniaj eksportu/i:/do not share workflow exports/i);
 });
 test(`${f}: graph after Configuration keeps secrets out of outputs, webhook and gateway request`,async()=>{
  // Configuration output intentionally contains the fallback secret (coordinator decision).
  // Exclude only that output; execute actual downstream code and expressions with HTTP stubs.
  for(const env of [null,{[envName]:'env-secret'}]) for(const badSignature of [false,true]) {
   const configuration={...config,ksefGatewayUrl:'https://gateway.example',webhookSecret:'configuration-secret'};
   const body=sellf?{event:'purchase.completed',data:{customer:{email:'test@example.com'},product:{name:'Product'},order:{amount:12300,currency:'pln',sessionId:'session-123'},invoice:{needsInvoice:true,nip:'5260250995'}}}:woo;
   const {raw,headers}=signed(badSignature?'wrong-secret':env?'env-secret':'configuration-secret',body);
   const refs={},outputs=[],requests=[],sd={};let name='Verify Signature',json={...configuration,headers,body},posts=0;
   const lookup=name=>({first:()=>({json:name==='Configuration (EDIT ME)'?configuration:refs[name]})});
   const evaluate=value=>value?.startsWith('={{')?new Function('$json','$',`return (${value.slice(3,-2).trim()})`)(json,lookup):value;
   const condition=c=>{
    const left=evaluate(c.leftValue);
    switch(c.operator.operation) {
     case 'true':return left===true;
     case 'false':return left===false;
     case 'equals':return left===c.rightValue;
     case 'notEquals':return left!==c.rightValue;
     default:assert.fail(c.operator.operation);
    }
   };
   let ended=false;
   for(let step=0;step<50;step++) {
    const node=d.nodes.find(n=>n.name===name);assert.ok(node,name);let port=0;
    if(node.type.endsWith('.code')) json=await run(d,name,json,{sd,refs,raw,env,configuration});
    else if(node.type.endsWith('.if')) port=node.parameters.conditions.conditions.every(condition)?0:1;
    else if(node.type.endsWith('.switch')) port=node.parameters.rules.values[0].conditions.conditions.every(condition)?0:1;
    else if(name==='Wake Gateway') json={status:'ok'};
    else if(name==='Send to KSeF Gateway') {
     requests.push({url:evaluate(node.parameters.url),body:evaluate(node.parameters.jsonBody)});posts++;
     json={statusCode:200,body:{success:true,data:{ksefNumber:'KSEF-123'}}};
    } else if(node.type.endsWith('.respondToWebhook')) {
     const response=JSON.parse(evaluate(node.parameters.responseBody));outputs.push(response);
     assert.equal(node.parameters.options.responseCode,badSignature?401:200);
     if(!badSignature) assert.equal(response.ksefNumber,'KSEF-123');
     ended=true;break;
    } else assert.fail(`Unexpected node ${name}`);
    refs[name]=json;outputs.push(json);
    name=d.connections[name]?.main[port]?.[0]?.node;
   }
   assert.equal(ended,true);assert.equal(posts,badSignature?0:1);
   const serialized=JSON.stringify({outputs,requests,sd});
   for(const secret of ['configuration-secret','env-secret']) assert.ok(!serialized.includes(secret),secret);
  }
 });
}

// Sellf classification: execute the shipped Code nodes, without provider/network access.
const sellfPurchase = {sessionId:'session-123',paymentIntentId:'pi-123',amount:123,
 productName:'Product',email:'buyer@example.com',invoiceCompany:'Buyer',needsInvoice:true,
 invoiceNip:'5260250995',invoiceAddress:'Street 1',invoiceCity:'Warszawa',invoiceCountry:'PL'};
for (const f of ['sellf-ksef','sellf-ksef-PL']) {
 const d=load(f);
 for (const [country,id,field,expected,rate] of [
  ['PL','5260250995','nip','5260250995',23],
  ['PL',' pl 526-025-09-95 ','nip','5260250995',23],
  [undefined,'526-025-09-95','nip','5260250995',23],
  ['DE','de 123-456-789','euVatNumber','DE123456789','np II'],
  ['FR','12345678901','euVatNumber','FR12345678901','np II'],
  ['GR','EL123456789','euVatNumber','EL123456789','np II'],
  ['XI','123456789','euVatNumber','XI123456789','np II'],
  ['US','12-3456789','taxId','12-3456789','np I'],
  ['GB','GB123456789','taxId','GB123456789','np I'],
 ]) test(`${f}: buyer ${country || 'missing country'} / ${id}`,async()=>{
  const result=JSON.parse(JSON.stringify(await run(d,'Build KSeF Payload',{
   ...sellfPurchase,invoiceCountry:country,invoiceNip:id
  })));
  assert.equal(result.invoice.buyer[field],expected);
  assert.equal(['nip','euVatNumber','taxId','noId'].filter(k=>k in result.invoice.buyer).length,1);
  assert.equal(result.invoice.buyer.address.country,country || 'PL');
  assert.equal(result.invoice.items[0].vatRate,rate);
  assert.equal(result.invoice.items[0].unitPrice,rate===23?100:123);
  // Gateway field contract: exactly one identity; EU 1–12 ASCII symbols; tax ID <=50.
  if(field==='nip') assert.match(expected,/^[0-9]{10}$/);
  if(field==='euVatNumber') assert.match(expected,/^[A-Z]{2}[A-Z0-9+*]{1,12}$/);
  if(field==='taxId') assert.ok(expected.trim().length>0 && expected.length<=50);
 });
 test(`${f}: domestic payload remains byte identical`,async()=>{
  const result=await run(d,'Build KSeF Payload',sellfPurchase);
  assert.equal(JSON.stringify(result),'\u007b"eventKey":"sellf:session-123","invoice":{"invoiceNumber":"FV/session-123","issueDate":"2026-01-01","saleDate":"2026-01-01","issuePlace":"Warszawa","currency":"PLN","type":"VAT","seller":{"nip":"123","address":{"city":"Warszawa"}},"buyer":{"nip":"5260250995","name":"Buyer","address":{"street":"Street 1","city":"Warszawa","country":"PL"}},"items":[{"name":"Product","unit":"szt.","quantity":1,"unitPrice":100,"vatRate":23}],"payment":{"paid":true,"date":"2026-01-01","method":"transfer"},"_meta":{"sessionId":"session-123","paymentIntentId":"pi-123","buyerEmail":"buyer@example.com"}}}');
 });
 test(`${f}: unsafe buyer/config skips through actual graph without HTTP or reservation`,async()=>{
  for (const input of [
   {invoiceCountry:'DE',invoiceNip:null}, {invoiceCountry:'FR',invoiceNip:'   '},
   {invoiceNip:'garbage'}, {invoiceNip:'123'}, {invoiceNip:123},
   {invoiceCountry:'DE',invoiceNip:'FR123456789'}, {invoiceCountry:'DE',invoiceNip:'DE'},
   {invoiceCountry:'DE',invoiceNip:'DE!123'}, {invoiceCountry:'DE',invoiceNip:'DE'+'1'.repeat(13)},
   {invoiceCountry:'US',invoiceNip:'!'}, {invoiceCountry:'US',invoiceNip:'X'.repeat(51)},
   {invoiceCountry:'ZZ'}, {invoiceCountry:'US',invoiceNip:null}, {needsInvoice:false},
   {configuration:{...config,defaultVatRate:22}},
   {configuration:{...config,euB2bVatRate:'invalid'}},
   {configuration:{...config,exportVatRate:'invalid'}},
   {configuration:{...config,defaultVatRate:'zw'}},
   {configuration:{...config,defaultVatRate:'0 WDT'}},
  ]) {
   const purchase={...sellfPurchase,...input};delete purchase.configuration;
   const configuration=input.configuration || config,sd={},refs={},logs=[];
   let name='Extract Purchase Data',json={body:{data:{customer:{email:purchase.email},
    product:{name:purchase.productName},order:{amount:12300,currency:'pln',sessionId:purchase.sessionId},
    invoice:{needsInvoice:purchase.needsInvoice,nip:purchase.invoiceNip,country:purchase.invoiceCountry}}}};
   for(let step=0;step<10;step++) {
    const node=d.nodes.find(n=>n.name===name);assert.ok(node,name);let port=0;
    const evaluate=s=>s.startsWith('={{')?new Function('$json',`return (${s.slice(3,-2).trim()})`)(json):s;
    if(node.type.endsWith('.code')) json=await run(d,name,json,{configuration,sd,refs,logs});
    else if(node.type.endsWith('.if') || node.type.endsWith('.switch')) {
     const conditions=node.parameters.conditions?.conditions || node.parameters.rules.values[0].conditions.conditions;
     port=conditions.every(c=>c.operator.operation==='true'?evaluate(c.leftValue)===true:evaluate(c.leftValue)!==c.rightValue)?0:1;
    } else if(node.type.endsWith('.respondToWebhook')) {
     const response=JSON.parse(evaluate(node.parameters.responseBody));
     assert.equal(response.skipped,true,JSON.stringify(input));
     assert.match(response.reason,/^pominięto: .+/);assert.equal(response.invoice,undefined);
     assert.deepEqual(sd,{});assert.deepEqual(logs,[]);break;
    } else assert.fail(`Unsafe purchase reached ${name}: ${JSON.stringify(input)}`);
    assert.notEqual(name,'Reserve Invoice','invalid purchase cannot reserve');
    refs[name]=json;name=d.connections[name]?.main[port]?.[0]?.node;
    assert.ok(step<9,'skip graph terminates');
   }
  }
 });
 test(`${f}: configured rates preserve net amounts and gateway rate types`,async()=>{
  for(const rate of ['np II','np I','0 WDT','0 EX',23,8,5,0,'zw']) {
   const configuration={...config,euB2bVatRate:rate,exportVatRate:'np I',exemptionBasis:'Art. 43'};
   for(const netAmount of [null,0,90.12]) {
    const result=await run(d,'Build KSeF Payload',{...sellfPurchase,invoiceCountry:'DE',invoiceNip:'DE123456789',netAmount},{configuration});
    assert.equal(result.invoice.items[0].vatRate,rate);
    const percentage=typeof rate==='number'?rate:0;
    assert.equal(result.invoice.items[0].unitPrice,Math.round((netAmount ?? 123/(1+percentage/100))*100)/100);
    if(rate==='zw') assert.equal(result.invoice.exemptionBasis,'Art. 43');
   }
  }
  const result=await run(d,'Build KSeF Payload',{...sellfPurchase,invoiceCountry:'US',invoiceNip:'12-3456789'},
   {configuration:{...config,exportVatRate:8}});
  assert.equal(result.invoice.items[0].vatRate,8);assert.equal(result.invoice.items[0].unitPrice,113.89);
 });
 test(`${f}: configuration and XSD EU country dictionary`,async()=>{
  const assignments=d.nodes.find(n=>n.name==='Configuration (EDIT ME)').parameters.assignments.assignments;
  assert.equal(assignments.find(a=>a.name==='euB2bVatRate')?.value,'np II');
  assert.equal(assignments.find(a=>a.name==='exportVatRate')?.value,'np I');
  const xsd=readFileSync(new URL('../../../src/KSeFGateway.Api.Tests/Schemas/schemat_FA(3)_v1-0E.xsd',import.meta.url),'utf8');
  const type=xsd.match(/<xsd:simpleType name="TKodyKrajowUE">([\s\S]*?)<\/xsd:simpleType>/)[1];
  const countries=[...type.matchAll(/<xsd:enumeration value="([A-Z]{2})"/g)].map(m=>m[1]);
  assert.ok(countries.includes('EL') && countries.includes('XI'));
  for(const country of countries.filter(c=>c!=='PL')) {
   const result=await run(d,'Build KSeF Payload',{...sellfPurchase,invoiceCountry:country==='EL'?'GR':country,invoiceNip:country+'123456789'});
   assert.equal(result.invoice.buyer.euVatNumber,country+'123456789');
   assert.equal(result.invoice.items[0].vatRate,'np II');
  }
 });
}

const wooDomesticSnapshot = "{\"skip\":false,\"eventKey\":\"woo:123\",\"invoice\":{\"invoiceNumber\":\"WOO/123\",\"issueDate\":\"2026-01-01\",\"saleDate\":\"2026-01-01\",\"issuePlace\":\"Warszawa\",\"currency\":\"PLN\",\"type\":\"VAT\",\"seller\":{\"nip\":\"123\",\"address\":{\"city\":\"Warszawa\"}},\"buyer\":{\"nip\":\"5260250995\",\"name\":\"undefined undefined\",\"address\":{\"street\":\"\",\"city\":\" \"}},\"items\":[{\"name\":\"Discounted item\",\"quantity\":3,\"unitPrice\":3.33333333,\"vatRate\":23},{\"name\":\"Shipping\",\"quantity\":1,\"unitPrice\":5,\"vatRate\":23},{\"name\":\"Fee\",\"quantity\":1,\"unitPrice\":2,\"vatRate\":23}],\"payment\":{\"paid\":false,\"date\":\"2026-01-01\",\"method\":\"transfer\"}}}";
const buyerIdMetaKeys = ['_billing_nip','billing_nip','_billing_vat_number','_billing_eu_vat_number','_vat_number','vat_number'];
for(const f of ['woocommerce-ksef','woocommerce-ksef-PL']) {
 const d=load(f);
 const transform=(country,id,configuration=config,key='billing_nip')=>run(d,'Transform to KSeF',{
  body:{...woo,billing:{country},meta_data:[{key,value:id}]}
 },{configuration});
 for(const [country,id,field,expected,rate] of [
  ['PL','5260250995','nip','5260250995',23],
  [undefined,' pl 526-025-09-95 ','nip','5260250995',23],
  [' de ','de 123-456-789','euVatNumber','DE123456789','0 WDT'],
  ['FR','12345678901','euVatNumber','FR12345678901','0 WDT'],
  ['GR','EL123456789','euVatNumber','EL123456789','0 WDT'],
  ['XI','123456789','euVatNumber','XI123456789','0 WDT'],
  ['US','12-3456789','taxId','12-3456789','0 EX'],
  ['GB','GB123456789','taxId','GB123456789','0 EX'],
 ]) test(`${f}: classified buyer ${country} / ${id} serializes gateway contract`,async()=>{
  const result=JSON.parse(JSON.stringify(await transform(country,id)));
  assert.equal(result.invoice.buyer[field],expected);
  assert.deepEqual(['nip','euVatNumber','taxId','noId'].filter(k=>k in result.invoice.buyer),[field]);
  if(field!=='nip') assert.equal(result.invoice.buyer.address.country,country.trim().toUpperCase());
  assert.deepEqual(result.invoice.items.map(i=>i.vatRate),[rate,rate,rate]);
  assert.deepEqual(result.invoice.items.map(i=>i.unitPrice),[3.33333333,5,2]);
  if(field==='nip') assert.match(expected,/^[0-9]{10}$/);
  if(field==='euVatNumber') assert.match(expected,/^[A-Z]{2}[A-Z0-9+*]{1,12}$/);
  if(field==='taxId') assert.ok(expected.length>0 && expected.length<=50);
 });
 test(`${f}: meta keys, configured order and first nonempty value`,async()=>{
  for(const key of [...buyerIdMetaKeys,'custom_vat']) {
   const configuration=key==='custom_vat'?{...config,buyerIdMetaKeys:['custom_vat']}:config;
   assert.equal((await transform('PL','PL526-025-09-95',configuration,key)).invoice.buyer.nip,'5260250995');
  }
  const result=await run(d,'Transform to KSeF',{body:{...woo,meta_data:[
   {key:'billing_nip',value:'1234567890'}, {key:'_billing_nip',value:'   '},
   {key:'_billing_nip',value:'5260250995'}
  ]}});
  assert.equal(result.invoice.buyer.nip,'5260250995');
 });
 const order=(line_items,fields={})=>run(d,'Transform to KSeF',{body:{...woo,line_items,shipping_lines:[],fee_lines:[],...fields}});
 const postcard={name:'Postcard',quantity:1,total:'0.30',total_tax:'0.02'};
 test(`${f}: domestic payload and standard tax rates`,async()=>{
  assert.equal(JSON.stringify(await run(d,'Transform to KSeF',{body:woo})),wooDomesticSnapshot);
  for(const [total,tax,expected] of [['10','2.3',23],['10','.8',8],['10','.5',5],['10','0',0],['0','0',23]]) {
   const result=await order([{name:'Item',quantity:1,total,total_tax:tax}]);
   assert.equal(result.invoice.items[0].vatRate,expected);
  }
 });
 test(`${f}: order tax IDs select the VAT rate for products, shipping and fees`,async()=>{
  const tax_lines=[{id:10,rate_id:32,rate_percent:8},{id:11,rate_id:'75',rate_percent:5}];
  const taxes=[{id:75,total:'0.015',subtotal:'0.015'}];
  const {invoice}=await order([{...postcard,taxes}],{tax_lines,total:'0.32'});
  assert.deepEqual(invoice.items,[{name:'Postcard',quantity:1,unitPrice:0.3,vatRate:5}]);
  const charges=await order([],{tax_lines,total:'0.64',
   shipping_lines:[{method_title:'Courier',total:'0.30',total_tax:'0.02',taxes}],
   fee_lines:[{name:'Box',total:'0.30',total_tax:'0.02',taxes:[{id:'32'}]}]});
  assert.deepEqual(charges.invoice.items.map(i=>[i.name,i.quantity,i.vatRate]),[['Courier',1,5],['Box',1,8]]);
 });
 test(`${f}: missing rate uses the closest rate that rounds to the line tax`,async()=>{
  for(const tax_lines of [undefined, [{rate_id:75}], [{rate_id:75,rate_percent:null}], [{rate_id:75,rate_percent:''}]]) {
   const line=tax_lines ? {...postcard,taxes:[{id:75}]} : postcard;
   const {invoice}=await order([line],{total:'0.32',tax_lines});
   assert.equal(invoice.items[0].vatRate,8);
   assert.equal(Math.round(invoice.items[0].unitPrice*108),32);
  }
 });
 test(`${f}: unsupported or unmatched VAT stops the transformation before reservation`,async()=>{
  await assert.rejects(order([{...postcard,taxes:[{id:75}]}],{tax_lines:[{rate_id:75,rate_percent:7}]}),/Postcard/);
  await assert.rejects(order([{...postcard,taxes:[{id:75},{id:76}]}],
   {tax_lines:[{rate_id:75,rate_percent:5},{rate_id:76,rate_percent:8}]}),/Postcard/);
  for(const total_tax of ['0.70','1.70','2.31','-0.01','abc'])
   await assert.rejects(order([{...postcard,total:'10.00',total_tax}]),/Postcard/);
 });
 test(`${f}: a tax entry without an amount does not add a second VAT rate to the line`,async()=>{
  const tax_lines=[{rate_id:1,rate_percent:23},{rate_id:2,rate_percent:8}];
  const taxes=(first,second)=>[{id:1,total:first},{id:2,total:second}];
  for(const empty of ['','0']) {
   const {invoice}=await order([
    {name:'Course',quantity:1,total:'100.00',total_tax:'23.00',taxes:taxes('23',empty)},
    {name:'Book',quantity:1,total:'100.00',total_tax:'8.00',taxes:taxes(empty,'8')}],{tax_lines,total:'231.00'});
   assert.deepEqual(invoice.items.map(i=>i.vatRate),[23,8]);
  }
  const charges=await order([],{tax_lines,total:'231.00',
   shipping_lines:[{method_title:'Courier',total:'100.00',total_tax:'23.00',taxes:taxes('23','')}],
   fee_lines:[{name:'Box',total:'100.00',total_tax:'8.00',taxes:taxes('0','8')}]});
  assert.deepEqual(charges.invoice.items.map(i=>i.vatRate),[23,8]);
 });
 test(`${f}: a zero tax amount selects its rate when the line has no charged tax`,async()=>{
  const tax_lines=[{rate_id:1,rate_percent:23},{rate_id:2,rate_percent:0},{rate_id:3,rate_percent:5}];
  const {invoice}=await order([
   {name:'Exempt',quantity:1,total:'10.00',total_tax:'0',taxes:[{id:1,total:''},{id:2,total:'0'}]},
   {name:'Standard',quantity:1,total:'10.00',total_tax:'2.30',taxes:[{id:1,total:'2.3'},{id:2,total:''}]},
   {name:'Sticker',quantity:1,total:'0.02',total_tax:'0',taxes:[{id:3,total:'0.00'}]}],{tax_lines,total:'22.32'});
  assert.deepEqual(invoice.items.map(i=>i.vatRate),[0,23,5]);
 });
 test(`${f}: two charged VAT rates on one line stop the transformation`,async()=>{
  await assert.rejects(order([{...postcard,taxes:[{id:75,total:'0.01'},{id:76,total:'0.02'}]}],
   {tax_lines:[{rate_id:75,rate_percent:5},{rate_id:76,rate_percent:8}]}),/Postcard/);
 });
 test(`${f}: gross uses VAT per rate and allows one grosz per line`,async()=>{
  const lines=['A','B'].map(name=>({name,quantity:1,total:'1.02',total_tax:'0.23'}));
  for(const total of ['2.50','2.49','2.53']) {
   const {invoice}=await order(lines,{total});
   assert.deepEqual(invoice.items.map(i=>[i.unitPrice,i.vatRate]),[[1.02,23],[1.02,23]]);
  }
  for(const total of ['2.48','3.51'])
   await assert.rejects(order(lines,{total}),e=>e.message.includes('2.51') && e.message.includes(total));
  await assert.rejects(order(woo.line_items,{...woo,total:'21.91'}),/20\.91.*21\.91/);
 });
 test(`${f}: a foreign gross is compared with the order total to all its decimal places`,async()=>{
  const send=total=>order([{name:'Print',quantity:1,total:'0.060',total_tax:'0.014'}],
   {total,billing:{country:'DE'},meta_data:[{key:'billing_nip',value:'DE123'}]});
  await assert.rejects(send('0.074'),e=>/\b0\.06\b/.test(e.message) && e.message.includes('0.074'));
  for(const total of ['0.07','0.05']) assert.equal((await send(total)).invoice.items[0].vatRate,'0 WDT',total);
  for(const total of ['0.0701','0.0499']) await assert.rejects(send(total),/differs from order total/,total);
 });
 test(`${f}: a matching domestic order with three decimal places passes the gross check`,async()=>{
  const {invoice}=await order([{name:'Print',quantity:1,total:'10.005',total_tax:'2.301'}],{total:'12.306'});
  assert.equal(invoice.items[0].vatRate,23);
 });
 test(`${f}: the allowed gross difference of one grosz per line is exact`,async()=>{
  const lines=['A','B'].map(name=>({name,quantity:1,total:'1.02',total_tax:'0.23'}));
  for(const total of ['2.53','2.49']) assert.equal((await order(lines,{total})).invoice.items.length,2,total);
  for(const total of ['2.5301','2.4899']) await assert.rejects(order(lines,{total}),/differs from order total/,total);
 });
 test(`${f}: foreign gross is always compared with the order total`,async()=>{
  const send=(country,total,extra={})=>{
   const tax=(Number(total)-100).toFixed(2);
   const line={name:'Course',quantity:1,total:'100.00',total_tax:tax,taxes:tax==='0.00'?[]:[{id:75,total:tax}]};
   return run(d,'Transform to KSeF',{body:{...woo,line_items:[line],shipping_lines:[],fee_lines:[],billing:{country},
    meta_data:[{key:'billing_nip',value:country+'123'}],total,tax_lines:tax==='0.00'?[]:[{rate_id:75,rate_percent:Number(tax)}]}},{configuration:{...config,...extra}});
  };
  for(const [country,total,extra,gross] of [
   ['DE','123.00',{},'100.00'],['US','123.00',{},'100.00'],
   ['DE','100.00',{euB2bVatRate:23},'123.00'],['DE','105.00',{euB2bVatRate:23},'123.00'],
  ]) await assert.rejects(send(country,total,extra),e=>e.message.includes(gross) && e.message.includes(total),`${country} ${total}`);
  assert.equal((await send('DE','100.00')).invoice.items[0].vatRate,'0 WDT');
  assert.equal((await send('DE','123.00',{euB2bVatRate:23})).invoice.items[0].vatRate,23);
 });
 test(`${f}: numeric text quantities reach the gateway as numbers`,async()=>{
  const {invoice}=await order([{...postcard,quantity:'3'}]);
  assert.equal(invoice.items[0].quantity,3);
 });
 test(`${f}: invalid quantities stop the transformation before reservation`,async()=>{
  for(const quantity of [0,'0','',null,undefined,'abc',-1,true,[3],'1.00000000000000001'])
   await assert.rejects(order([{...postcard,quantity}]),/Postcard/);
  await assert.rejects(order([],{shipping_lines:[{method_title:'Courier',quantity:0,total:'5'}]}),/Courier/);
  await assert.rejects(order([],{fee_lines:[{name:'Box',quantity:'',total:'5'}]}),/Box/);
 });
 test(`${f}: line totals match the order to the grosz or stop the workflow`,async()=>{
  const line=(quantity,total)=>run(d,'Transform to KSeF',{body:{...woo,line_items:[{name:'Prints',quantity,total,total_tax:'0'}],shipping_lines:[],fee_lines:[]}});
  assert.equal((await line(3,'10.00')).invoice.items[0].unitPrice,3.33333333);
  await assert.rejects(line(1500000,'6000.01'),/Prints/);
  // 1500000 x 0.00400023 is exactly 6000.345, which the gateway rounds to 6000.35.
  assert.equal((await line(1500000,'6000.35')).invoice.items[0].unitPrice,0.00400023);
  await assert.rejects(line(1500000,'6000.34'),/Prints/);
  assert.equal((await line(1,'1.005')).invoice.items[0].unitPrice,1.005);
  // The nearest price misses the total by a grosz; the next one, 0.00000001 away, gives it.
  for(const [quantity,total,unitPrice] of [[64,'10.075',0.15742188],[3,'10.015',3.33833334],[1,'1.004999999',1.00499999],[1,1e-7,1e-7]])
   assert.equal((await line(quantity,total)).invoice.items[0].unitPrice,unitPrice,`${quantity} for ${total}`);
  await assert.rejects(line(1,'1,23'),/Prints/);
 });
 test(`${f}: only lines within the gateway limits leave the transformation`,async()=>{
  const order=(line_items,fee_lines=[],shipping_lines=[])=>run(d,'Transform to KSeF',{body:{...woo,line_items,fee_lines,shipping_lines}});
  const line=(quantity,total)=>order([{name:'Prints',quantity,total,total_tax:'0'}]);
  for(const [quantity,total] of [
   [0.000001,'99999999.999999999'],[-3,'-10.015'],[3,'-10.015'],[0.0000001,'1'],[0.000001000000000000001,'1'],
   [1e16,'1'],[1,'100000000000000'],[2,'100000000000000'],
  ]) await assert.rejects(line(quantity,total),/Prints/,`${quantity} for ${total}`);
  await assert.rejects(order(woo.line_items,[{name:'Rebate',total:'-5.00',total_tax:'-1.15'}]),/Rebate/);
  for(const [quantity,total,unitPrice] of [
   [64,'10.075',0.15742188],[0.000001,'1',1000000],[1,'-0.004',0],[1,'99999999999999.98',99999999999999.98],[35,'99999999999999.933',2857142857142.855],
  ]) assert.equal((await line(quantity,total)).invoice.items[0].unitPrice,unitPrice,`${quantity} for ${total}`);
  const free=await order(woo.line_items,[],[{method_title:'Free shipping',total:'0.00',total_tax:'0.00'}]);
  assert.deepEqual(free.invoice.items.map(i=>i.unitPrice),[3.33333333,0]);
 });
 test(`${f}: configured goods/services rates preserve net and exemption contract`,async()=>{
  for(const [country,id,key,rates] of [['DE','DE123456789','euB2bVatRate',['0 WDT','np II']],['US','12-3456789','exportVatRate',['0 EX','np I','zw']]]) {
   for(const rate of rates) {
    const result=await transform(country,id,{...config,[key]:rate,exemptionBasis:'Art. 43'});
    assert.deepEqual(result.invoice.items.map(i=>i.vatRate),[rate,rate,rate]);
    assert.deepEqual(result.invoice.items.map(i=>i.unitPrice),[3.33333333,5,2]);
    if(rate==='zw') assert.equal(result.invoice.exemptionBasis,'Art. 43');
   }
  }
 });
 test(`${f}: invalid buyers/config skip through graph without reservation or HTTP`,async()=>{
  for(const [country,id,configuration] of [
   ['DE',null],['PL',''],['PL','123'],['PL',123],['DE','FR123456789'],['DE','DE'],
   ['DE','DE!123'],['DE','DE'+'1'.repeat(13)],['US','!'],['US','X'.repeat(51)],['ZZ','123'],['US',null],
   ['DE','DE123',{...config,euB2bVatRate:'bad'}],['US','123',{...config,exportVatRate:'0 WDT'}],
   ['US','123',{...config,exportVatRate:'zw'}],['PL','5260250995',{...config,buyerIdMetaKeys:'bad'}],
  ]) {
   let json={body:{...woo,billing:{country},meta_data:[{key:'billing_nip',value:id}]}},name='Transform to KSeF',ended=false;
   const sd={},logs=[];
   for(let step=0;step<5;step++) {
    const node=d.nodes.find(n=>n.name===name);assert.ok(node,name);let port=0;
    const evaluate=s=>new Function('$json',`return (${s.slice(3,-2).trim()})`)(json);
    if(node.type.endsWith('.code')) json=await run(d,name,json,{configuration:configuration||config,sd,logs});
    else if(node.type.endsWith('.if')) port=node.parameters.conditions.conditions.every(c=>c.operator.operation==='false'?evaluate(c.leftValue)===false:evaluate(c.leftValue)===true)?0:1;
    else if(node.type.endsWith('.respondToWebhook')) {
     const response=JSON.parse(evaluate(node.parameters.responseBody));
     assert.equal(response.skipped,true);assert.match(response.reason,/^pominięto: .+/);
     assert.equal(response.invoice,undefined);assert.deepEqual(sd,{});assert.deepEqual(logs,[]);ended=true;break;
    } else assert.fail(`Invalid invoice reached ${name}`);
    name=d.connections[name]?.main[port]?.[0]?.node;
    assert.notEqual(name,'Reserve Invoice');
   }
   assert.equal(ended,true);
  }
 });
 test(`${f}: shipped configuration defaults and entire EU dictionary`,async()=>{
  const assignments=d.nodes.find(n=>n.name==='Configuration (EDIT ME)').parameters.assignments.assignments;
  const configuration=Object.fromEntries(assignments.map(a=>[a.name,a.value]));
  assert.equal(configuration.euB2bVatRate,'0 WDT');assert.equal(configuration.exportVatRate,'0 EX');
  assert.deepEqual(configuration.buyerIdMetaKeys,buyerIdMetaKeys);
  const xsd=readFileSync(new URL('../../../src/KSeFGateway.Api.Tests/Schemas/schemat_FA(3)_v1-0E.xsd',import.meta.url),'utf8');
  const type=xsd.match(/<xsd:simpleType name="TKodyKrajowUE">([\s\S]*?)<\/xsd:simpleType>/)[1];
  for(const [,country] of type.matchAll(/<xsd:enumeration value="([A-Z]{2})"/g)) {
   if(country==='PL') continue;
   const result=await transform(country,country+'123456789',configuration);
   assert.equal(result.invoice.buyer.euVatNumber,country+'123456789');
   assert.equal(result.invoice.items[0].vatRate,'0 WDT');
  }
 });
}

// Sellf order values: Extract Purchase Data feeds Build KSeF Payload, as in the shipped graph.
const absent = Symbol('absent');
for (const f of ['sellf-ksef','sellf-ksef-PL']) {
 const d=load(f);
 const build=async(order,invoice={})=>{
  const value={amount:12300,currency:'pln',sessionId:'session-123',...order};
  for(const [key,v] of Object.entries(value)) if(v===absent) delete value[key];
  const data={customer:{email:'buyer@example.com'},product:{name:'Course'},order:value,
   invoice:{needsInvoice:true,nip:'5260250995',...invoice}};
  return run(d,'Build KSeF Payload',await run(d,'Extract Purchase Data',{body:{data}}));
 };
 for (const [label,order,shown] of [
  ['negative amount',{amount:-500},'-5'],
  ['absent amount',{amount:absent},'null'],
  ['null amount',{amount:null},'null'],
  ['empty amount',{amount:''},'""'],
  ['blank amount',{amount:' '},'" "'],
  ['non-numeric amount',{amount:'abc'},'"abc"'],
  ['unit price 1e14 from gross',{amount:1.23e16},'123000000000000'],
  ['unit price 1e14 from net',{netTotal:1e16},'100000000000000'],
  ['negative net total',{netTotal:-1},'-0.01'],
  ['empty net total',{netTotal:''},'""'],
  ['non-numeric net total',{netTotal:'abc'},'"abc"'],
 ]) test(`${f}: ${label} stops for a manual invoice`,async()=>{
  await assert.rejects(build(order),{message:`Course: order value ${shown} cannot be invoiced; issue this invoice manually`});
 });
 for (const [label,order,price] of [
  ['123',{},100],['zero',{amount:0},0],['zero net total',{netTotal:0},0],['net total 90.12',{netTotal:9012},90.12],
  ['text amount',{amount:'12300'},100],['null net total',{netTotal:null},100],
 ]) test(`${f}: order value ${label} is invoiced`,async()=>{
  assert.equal((await build(order)).invoice.items[0].unitPrice,price);
 });
 test(`${f}: missing amount without an invoice to issue is still skipped`,async()=>{
  for(const invoice of [{needsInvoice:false},{nip:null}]) {
   const result=await build({amount:absent},invoice);
   assert.equal(result.skipped,true);assert.match(result.reason,/^pominięto: .+/);
  }
 });
}

for(const f of files) {
 const d=load(f),sellf=f.startsWith('sellf');
 const node=name=>d.nodes.find(n=>n.name===name);
 const evaluate=(value,json)=>new Function('$json',`return (${value.slice(3,-2).trim()})`)(json);
 const needsRate=json=>evaluate(node('Needs Rate?').parameters.conditions.conditions[0].leftValue,json);
 const order=(currency,rate=23)=>({skip:false,eventKey:'order:1',invoice:{currency,items:[{vatRate:'np II'},{vatRate:rate}],payment:{date:'2026-12-28'}}});
 const nbp=(rates,code='EUR',statusCode=200)=>({statusCode,body:{table:'A',code,rates}});
 test(`${f}: only foreign currency with Polish VAT asks for a rate, before reservation`,()=>{
  for(const [currency,rate,expected] of [['EUR',23,true],['USD',5,true],['EUR',0,false],['EUR','0 WDT',false],['EUR','zw',false],['PLN',23,false]])
   assert.equal(needsRate(order(currency,rate)),expected,`${currency} ${rate}`);
  const next=(name,port=0)=>d.connections[name].main[port][0].node;
  assert.deepEqual([next('Invoice Valid?'),next('Needs Rate?'),next('Needs Rate?',1),next('Get NBP Rate'),next('Add Rate')],
   ['Needs Rate?','Get NBP Rate','Reserve Invoice','Add Rate','Reserve Invoice']);
 });
 test(`${f}: the last rate before the payment day reaches the invoice`,async()=>{
  assert.equal(evaluate(node('Get NBP Rate').parameters.url,order('EUR')),'https://api.nbp.pl/api/exchangerates/rates/a/EUR/2026-12-18/2026-12-27/?format=json');
  const input=order('EUR');
  const result=await run(d,'Add Rate',nbp([{effectiveDate:'2026-12-22',mid:4.4316},{effectiveDate:'2026-12-23',mid:4.4388}]),{refs:{'Invoice Valid?':input}});
  assert.deepEqual(result,{...input,invoice:{...input.invoice,exchangeRate:4.4388}});
 });
 test(`${f}: without a usable rate the run stops`,async()=>{
  const good={effectiveDate:'2026-12-23',mid:4.4388};
  for(const response of [nbp([good],'EUR',500),nbp([good],'USD'),nbp([]),nbp(undefined),{error:{message:'timeout'}},{statusCode:404,body:'404 NotFound'},
   nbp([{...good,mid:0}]),nbp([{...good,mid:0.00022133}]),nbp([{...good,mid:undefined}]),nbp([{...good,effectiveDate:'2026-12-28'}])])
   await assert.rejects(run(d,'Add Rate',response,{refs:{'Invoice Valid?':order('EUR')}}),/No usable NBP rate of EUR before 2026-12-28/);
 });
 test(`${f}: the built payload carries the payment date the rate depends on`,async()=>{
  const payload=sellf?await run(d,'Build KSeF Payload',{...sellfPurchase,currency:'EUR'}):await run(d,'Transform to KSeF',{body:{...woo,currency:'EUR',date_paid:'2025-12-30T10:00:00'}});
  assert.equal(needsRate(payload),true);
  assert.equal(payload.invoice.payment.date,sellf?'2026-01-01':'2025-12-30');
 });
}

for(const f of files) test(`${f}: the webhook address is the same however the template is imported`,()=>{
 // Without webhookId n8n puts the workflow id and the node name in front of the path.
 const webhook=load(f).nodes.find(n=>n.type.endsWith('.webhook'));
 assert.equal(webhook.webhookId,webhook.parameters.path);
});

for(const f of files) test(`${f}: both sides of a boolean condition are boolean, as strict n8n conditions require`,()=>{
 const conditions=value=>!value||typeof value!=='object'?[]:value.operator&&'leftValue' in value?[value]:Object.values(value).flatMap(conditions);
 const found=load(f).nodes.flatMap(n=>conditions(n.parameters)).filter(c=>c.operator.type==='boolean');
 assert.ok(found.length);
 for(const c of found) assert.equal(typeof c.rightValue,'boolean',c.leftValue);
});
