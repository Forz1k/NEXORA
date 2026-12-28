"use strict";
// Loaded by a test-only file:// document after production ui.js. No runtime switch,
// remote credentials or network. Fake fetch is installed before any click.
(async()=>{
 const $=id=>document.getElementById(id), scenario=document.documentElement.dataset.qaCase;
 let failure="exception";
 const ins=(yes,code="state")=>{if(!yes){failure=code;throw new Error("fixture gate");}};
 const width=Number(document.documentElement.dataset.qaWidth||402),height=Number(document.documentElement.dataset.qaHeight||874);
 ins((width===402&&height===874)||(width===320&&height===640)||(width===844&&height===390),"fixture-size");
 let calls=[],cap=scenario==="files"?["connect.synthetic-transfer"]:scenario==="appearance"?["connect.synthetic-night-preview"]:[];
 const fixtureDevice="Тестовый пульт", fixtureId="0000ABCD";
 Object.defineProperty(window,"fetch",{value:async (url,init)=>{
   ins(location.protocol==="file:"&&init.method==="POST"&&init.credentials==="omit"&&init.cache==="no-store"&&init.redirect==="error","fetch-fence");
   const u=String(url);calls.push(u);
   let body;
   if(u==="/v1/pair")body={ticket:"fixture-ticket-only",id:fixtureId};
   else if(u==="/v1/claim")body=scenario==="waiting"?{status:"waiting"}:{status:"connected",session:"fixture-session-only"};
   else if(u==="/v1/status")body={device:fixtureDevice,uptimeSeconds:3,capabilities:cap};
   else throw new Error("route");
   return {ok:true,status:200,json:async()=>body};
 }});
 try{
   ins(location.protocol==="file:"&&["join","waiting","home","files","connection","appearance"].includes(scenario),"fixture-case");
   if(scenario!=="join"){
     $("label").value=fixtureDevice;$("code").value="00000000";$("pairform").requestSubmit();
     for(let i=0;i<80;i++){if(scenario==="waiting"?!$("wait").hidden:!$("active").hidden)break;await new Promise(r=>setTimeout(r,5))}
     if(scenario==="waiting")ins(!$("wait").hidden&&$("pairid").textContent===fixtureId&&$("active").hidden,"waiting-state");
     else{
       ins(!$("active").hidden&&$("devname").textContent===fixtureDevice,"active-state");
       const button=$("nav-"+scenario);ins(!button.disabled,"nav-disabled");button.click();
       ins(!$("panel-"+scenario).hidden&&button.getAttribute("aria-current")==="page","nav-state");
       ins(($("nav-files").disabled)===(scenario!=="files")&&($("nav-appearance").disabled)===(scenario!=="appearance"),"scope-state");
     }
   }else ins(!$("join").hidden&&$("active").hidden&&$("nav-files").disabled,"join-state");
   if(scenario==="home")ins(!$("quick-connection").hidden && $("quick-files").hidden && $("quick-appearance").hidden && !document.querySelector(".home-art").closest("section[hidden]"),"home-state");
   if(scenario==="files")ins(!$("transferempty").hidden && document.querySelector(".sample-file strong").textContent==="nexora-connect-fixture.txt","files-state");
   if(scenario==="appearance")ins(!document.querySelector(".night-art").closest("section[hidden]") && $("previewstart").classList.contains("primary"),"appearance-state");
   if(scenario==="connection")ins($("grant-files").textContent==="Недоступно" && !$("leave").closest("[hidden]"),"connection-state");
   const expected=scenario==="join"?[]:scenario==="waiting"?["/v1/pair","/v1/claim"]:["/v1/pair","/v1/claim","/v1/status"];
   ins(JSON.stringify(calls)===JSON.stringify(expected),"routes");ins(!$("code").value,"code-not-cleared");
   // Use actual layout viewport excluding classic scrollbars for element geometry; keep
   // the outer CSS viewport assertion exactly as before. On Windows innerWidth includes
   // the scrollbar (e.g. 320), while the fixed nav ends at clientWidth (e.g. 305).
   // A narrow viewport that really overflows horizontally is still a failure.
   document.querySelector("footer").textContent="Изолированный пример интерфейса · без подключения к ПК";
   const root=document.documentElement,cw=root.clientWidth,ch=root.clientHeight;
   ins(innerWidth===width&&innerHeight===height&&cw>0&&cw<=innerWidth&&ch>0&&ch<=innerHeight,"viewport");
   ins(root.scrollWidth<=cw,"horizontal-overflow");
   ins(getComputedStyle(document.body).backgroundColor!=="rgb(255, 255, 255)"&&getComputedStyle(document.querySelector("nav")).position==="fixed","theme-nav");
   const visible=document.querySelectorAll("nav button");ins(visible.length===4&&[...visible].every(b=>b.getBoundingClientRect().height>=44),"nav-touch");
   const nav=document.querySelector("nav").getBoundingClientRect(), shown=e=>e.getClientRects().length>0;
   ins(nav.top>0&&Math.abs(nav.bottom-ch)<=1&&Math.abs(nav.left)<=.1&&Math.abs(nav.right-cw)<=1,"nav-bounds");
   // Every real visible action is touch sized, contained by the page and reachable without
   // falling under the fixed bottom bar. Long safe-area/zoom content may legitimately scroll.
   const actions=[...document.querySelectorAll("main button, main input")].filter(shown);
   for(const action of actions){
     // Only static ID names from this very fixed fixture may leave its opaque local file origin.
     const id=/^[a-z][a-z0-9-]{0,40}$/.test(action.id)?action.id:"pair-submit";
     let r=action.getBoundingClientRect();ins(r.height>=44&&r.left>=0&&r.right<=cw+.1,"action-size-"+id);
     action.scrollIntoView({block:"center",inline:"nearest"});r=action.getBoundingClientRect();
     ins(r.top>=-.1&&r.bottom<=nav.top+.5,"action-clipped-"+id);
     const hit=document.elementFromPoint(Math.min(cw-1,(r.left+r.right)/2),(r.top+r.bottom)/2);
     ins(hit===action||action.contains(hit),"action-hit-"+id);
   }
   ins(actions.length>0&&document.querySelectorAll("input[type=file]").length===0,"action-catalog");
   document.activeElement?.blur();window.scrollTo(0,0);
   document.documentElement.setAttribute("data-qa-result","pass-"+scenario+"-"+width+"x"+height);
   // Opaque local file origins cannot share DOM. Only this fixed case receipt crosses to the
   // isolated headless capture stage. No ID, text, clock, href, grant or proof crosses.
   if(parent!==window)parent.postMessage("layout:"+scenario+":"+width+"x"+height,"*");
 }catch{
   const root=document.documentElement;
   const dims=[innerWidth,innerHeight,root.clientWidth,root.clientHeight,root.scrollWidth].map(n=>Math.max(0,Math.min(4096,Math.round(n)||0))).join("-");
   const detail=failure+"-vp-"+dims;
   root.setAttribute("data-qa-result","failed");root.setAttribute("data-qa-failure",detail);
   if(parent!==window)parent.postMessage("layout-failure:"+scenario+":"+width+"x"+height+":"+detail,"*");
 }
})()
