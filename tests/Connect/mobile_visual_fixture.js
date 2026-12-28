"use strict";
// Loaded by a test-only file:// document after production ui.js. No runtime switch,
// remote credentials or network. Fake fetch is installed before any click.
(async()=>{
 const $=id=>document.getElementById(id), scenario=document.documentElement.dataset.qaCase;
 const ins=(yes)=>{if(!yes)throw new Error("state")};
 const width=Number(document.documentElement.dataset.qaWidth||402),height=Number(document.documentElement.dataset.qaHeight||874);
 ins((width===402&&height===874)||(width===320&&height===640)||(width===844&&height===390));
 let calls=[],cap=scenario==="files"?["connect.synthetic-transfer"]:scenario==="appearance"?["connect.synthetic-night-preview"]:[];
 const fixtureDevice="Тестовый пульт", fixtureId="0000ABCD";
 Object.defineProperty(window,"fetch",{value:async (url,init)=>{
   ins(location.protocol==="file:"&&init.method==="POST"&&init.credentials==="omit"&&init.cache==="no-store"&&init.redirect==="error");
   const u=String(url);calls.push(u);
   let body;
   if(u==="/v1/pair")body={ticket:"fixture-ticket-only",id:fixtureId};
   else if(u==="/v1/claim")body=scenario==="waiting"?{status:"waiting"}:{status:"connected",session:"fixture-session-only"};
   else if(u==="/v1/status")body={device:fixtureDevice,uptimeSeconds:3,capabilities:cap};
   else throw new Error("route");
   return {ok:true,status:200,json:async()=>body};
 }});
 try{
   ins(location.protocol==="file:"&&["join","waiting","home","files","connection","appearance"].includes(scenario));
   if(scenario!=="join"){
     $("label").value=fixtureDevice;$("code").value="00000000";$("pairform").requestSubmit();
     for(let i=0;i<80;i++){if(scenario==="waiting"?!$("wait").hidden:!$("active").hidden)break;await new Promise(r=>setTimeout(r,5))}
     if(scenario==="waiting")ins(!$("wait").hidden&&$("pairid").textContent===fixtureId&&$("active").hidden);
     else{
       ins(!$("active").hidden&&$("devname").textContent===fixtureDevice);
       const button=$("nav-"+scenario);ins(!button.disabled);button.click();
       ins(!$("panel-"+scenario).hidden&&button.getAttribute("aria-current")==="page");
       ins(($("nav-files").disabled)===(scenario!=="files")&&($("nav-appearance").disabled)===(scenario!=="appearance"));
     }
   }else ins(!$("join").hidden&&$("active").hidden&&$("nav-files").disabled);
   if(scenario==="home")ins(!$("quick-connection").hidden && $("quick-files").hidden && $("quick-appearance").hidden && !document.querySelector(".home-art").closest("section[hidden]"));
   if(scenario==="files")ins(!$("transferempty").hidden && document.querySelector(".sample-file strong").textContent==="nexora-connect-fixture.txt");
   if(scenario==="appearance")ins(!document.querySelector(".night-art").closest("section[hidden]") && $("previewstart").classList.contains("primary"));
   if(scenario==="connection")ins($("grant-files").textContent==="Недоступно" && !$("leave").closest("[hidden]"));
   const expected=scenario==="join"?[]:scenario==="waiting"?["/v1/pair","/v1/claim"]:["/v1/pair","/v1/claim","/v1/status"];
   ins(JSON.stringify(calls)===JSON.stringify(expected));ins(!$("code").value);
   ins(document.documentElement.scrollWidth<=innerWidth&&innerWidth===width&&innerHeight===height);
   ins(getComputedStyle(document.body).backgroundColor!=="rgb(255, 255, 255)"&&getComputedStyle(document.querySelector("nav")).position==="fixed");
   const visible=document.querySelectorAll("nav button");ins(visible.length===4&&[...visible].every(b=>b.getBoundingClientRect().height>=44));
   const nav=document.querySelector("nav").getBoundingClientRect(), shown=e=>e.getClientRects().length>0;
   ins(nav.top>0&&Math.abs(nav.bottom-innerHeight)<=1&&nav.left===0&&Math.abs(nav.right-innerWidth)<=1);
   // Every real visible action is touch sized, contained by the page and reachable without
   // falling under the fixed bottom bar. Long safe-area/zoom content may legitimately scroll.
   const actions=[...document.querySelectorAll("main button, main input")].filter(shown);
   for(const action of actions){
     let r=action.getBoundingClientRect();ins(r.height>=44&&r.left>=0&&r.right<=innerWidth+0.1);
     action.scrollIntoView({block:"center",inline:"nearest"});r=action.getBoundingClientRect();
     ins(r.top>=-0.1&&r.bottom<=nav.top+0.5);
     const hit=document.elementFromPoint(Math.min(innerWidth-1,(r.left+r.right)/2),(r.top+r.bottom)/2);
     ins(hit===action||action.contains(hit));
   }
   ins(actions.length>0&&document.querySelectorAll("input[type=file]").length===0);
   document.activeElement?.blur();window.scrollTo(0,0);
   // No real peer, uptime or clock is asserted; label the fixture in the client footer.
   document.querySelector("footer").textContent="Изолированный пример интерфейса · без подключения к ПК";
   document.documentElement.setAttribute("data-qa-result","pass-"+scenario+"-"+width+"x"+height);
   // Opaque local file origins cannot share DOM. Only this fixed case receipt crosses to the
   // isolated headless capture stage. No ID, text, clock, href, grant or proof crosses.
   if(parent!==window)parent.postMessage("layout:"+scenario+":"+width+"x"+height,"*");
 }catch{document.documentElement.setAttribute("data-qa-result","failed");}
})()
