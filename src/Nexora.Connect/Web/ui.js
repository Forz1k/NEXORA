"use strict";
const $=id=>document.getElementById(id);
let ticket="",session="",epoch=0,timer=0;
let transferId="",transferTimer=0,transferEpoch=0;
const fixtureName="nexora-connect-fixture.txt";
function clearTransfer(){
 transferEpoch++;clearTimeout(transferTimer);transferId="";$("transferdetails").hidden=true;$("transferstart").disabled=false;
 $("transferprogress").value=0;$("transferid").textContent="";$("transferstatus").textContent="";$("transfercount").textContent="";
}
function transferMessage(msg){$("transferdetails").hidden=false;$("transferstatus").textContent=msg;}

function view(id,msg=""){const changed=$(id).hidden;for(const k of ["join","wait","active"])$(k).hidden=k!==id;$("info").textContent=msg;if(changed){const target=$(id).querySelector("input,button");if(target)target.focus({preventScroll:true});}}
function reset(msg){clearTransfer();$("transferlab").hidden=true;epoch++;clearTimeout(timer);ticket="";session="";$("code").value="";$("pairid").textContent="";$("devname").textContent="";view("join",msg);}
async function req(path,body,proof){
 const headers={"Content-Type":"application/json"};if(proof)headers["X-Nexora-Proof"]=proof;
 const r=await fetch("/v1/"+path,{method:"POST",headers,body:JSON.stringify(body),cache:"no-store",credentials:"omit",redirect:"error",signal:AbortSignal.timeout(6000)});
 if(!r.ok)throw Error(r.status===429?"Слишком много запросов. Подожди немного.":r.status===403?"Нет доступа: код неверен, истёк или доступ отозван.":"Запрос не выполнен.");
 return r.status===204?null:r.json();
}
async function status(e){
 try{const x=await req("status",{},session);if(e!==epoch)return;
 $("devname").textContent=x.device;$("uptime").textContent=x.uptimeSeconds+" с";$("checked").textContent=new Date().toLocaleTimeString("ru",{hour:"2-digit",minute:"2-digit",second:"2-digit"});view("active");$("transferlab").hidden=!x.capabilities.includes("connect.synthetic-transfer");
 $("capdescription").textContent=$("transferlab").hidden?"Разрешён только просмотр состояния этой сессии. Права на управление системой не выдавались.":"Просмотр состояния; тестовые байты — после отдельного разрешения. Управления системой нет.";
 }catch(err){if(e===epoch)reset(err.message);}
}
async function poll(e){
 try{const x=await req("claim",{},ticket);if(e!==epoch)return;
 if(x.status==="waiting"){timer=setTimeout(()=>poll(e),1500);return;}
 if(x.status!=="connected"||!x.session)throw Error("Сессия не создана.");
 ticket="";session=x.session;await status(e);
 }catch(err){if(e===epoch)reset(err.message);}
}
$("pairform").addEventListener("submit",async ev=>{
 ev.preventDefault();const e=++epoch,btn=ev.submitter;if(btn)btn.disabled=true;
 try{const x=await req("pair",{code:$("code").value,label:$("label").value.trim()});if(e!==epoch)return;
 $("code").value="";ticket=x.ticket;$("pairid").textContent=x.id;view("wait");$("cancel").focus();await poll(e);
 }catch(err){if(e===epoch)reset(err.message);}finally{if(btn)btn.disabled=false;}
});
$("cancel").onclick=async()=>{const p=ticket;reset("Отменяем заявку…");const e=epoch;if(p)try{await req("cancel",{},p);if(e===epoch)reset("Заявка отменена.");}catch{if(e===epoch)reset("Подтверждения отмены нет. Отзови заявку на ПК или дождись истечения срока.");}};
$("refresh").onclick=()=>status(epoch);
$("leave").onclick=async()=>{const e=epoch,p=session;try{await req("disconnect",{},p);if(e===epoch)reset("Сессия завершена.");}catch(err){if(e===epoch)reset(err.message);}};
window.addEventListener("pagehide",()=>{clearTransfer();epoch++;clearTimeout(timer);ticket="";session="";});
window.addEventListener("pageshow",e=>{if(e.persisted)reset("Для новой сессии запроси код на ПК.");});

async function sendFixture(e,proof,fixture,offset){
 while(e===transferEpoch && offset<fixture.length){
  const piece=fixture.slice(offset,offset+512);
  const r=await fetch("/v1/transfer/chunk",{method:"POST",headers:{"Content-Type":"application/octet-stream","X-Nexora-Proof":proof,"X-Nexora-Transfer":transferId,"X-Nexora-Offset":String(offset)},body:piece,cache:"no-store",credentials:"omit",redirect:"error",signal:AbortSignal.timeout(6000)});
  if(!r.ok)throw Error("Передача остановлена.");
  const x=await r.json();if(e!==transferEpoch)return;
  if(x.id!==transferId||x.received!==offset+piece.length||x.published!==false||x.storage!=="memory-only")throw Error("Некорректное подтверждение.");
  offset=x.received;$("transferprogress").value=offset;$("transfercount").textContent=offset+" / "+fixture.length+" байт";transferMessage("Проверено "+offset+" / "+fixture.length+" байт");
  if(offset===fixture.length){
   if(x.phase!=="verified"||x.verifiedSha256!==await fixtureHash(fixture))throw Error("Дайджест не совпал.");
   if(e!==transferEpoch)return;
   transferMessage("SHA-256 совпал. Файл не сохранён.");$("transfercancel").textContent="Закрыть отчёт";return;
  }
 }
}
async function fixtureHash(bytes){return Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",bytes)),b=>b.toString(16).padStart(2,"0")).join("").toUpperCase();}
async function watchTransfer(e,proof,fixture){
 try{
  const x=await req("transfer/status",{id:transferId},proof);if(e!==transferEpoch)return;
  if(x.id!==transferId||x.published!==false)throw Error("Некорректное подтверждение.");
  if(x.phase==="pending"){transferTimer=setTimeout(()=>watchTransfer(e,proof,fixture),1000);return;}
  if(x.phase!=="approved"||x.received!==0)throw Error("Передача недоступна.");
  await sendFixture(e,proof,fixture,0);
 }catch(err){
  if(e===transferEpoch){transferMessage(err.message+" Отмени отчёт или дождись истечения срока.");$("transfercancel").textContent="Отменить передачу";}
 }
}
$("transferstart").onclick=async()=>{
 if(!session||!window.isSecureContext)return;
 clearTransfer();const e=++transferEpoch,proof=session;
 $("transferstart").disabled=true;$("transfercancel").hidden=false;$("transfercancel").textContent="Отменить передачу";
 try{
  const bytes=new TextEncoder().encode("NEXORA CONNECT SYNTHETIC TRANSFER FIXTURE v1.\n".repeat(96));
  const digest=await fixtureHash(bytes);
  const x=await req("transfer/request",{name:fixtureName,size:String(bytes.length),sha256:digest,contentType:"text/plain"},proof);
  if(e!==transferEpoch)return;
  if(x.phase!=="pending"||x.published!==false)throw Error("Заявка не создана.");
  transferId=x.id;$("transferid").textContent=x.id;$("transferprogress").max=bytes.length;$("transfercount").textContent="0 / "+bytes.length+" байт";
  transferMessage("Сверь ID в консоли ПК. Разрешение: transfer-approve ID.");
  await watchTransfer(e,proof,bytes);
 }catch(err){if(e===transferEpoch){transferMessage(err.message);if(!transferId){$("transferstart").disabled=false;$("transfercancel").hidden=true;}}}
};
$("transfercancel").onclick=async()=>{
 const id=transferId,proof=session;clearTransfer();$("transfercancel").hidden=false;const e=transferEpoch;
 if(id&&proof)try{await req("transfer/cancel",{id},proof);}catch{if(e===transferEpoch)transferMessage("Нет подтверждения отмены; проверь консоль. Действие истечёт автоматически.");}
};
