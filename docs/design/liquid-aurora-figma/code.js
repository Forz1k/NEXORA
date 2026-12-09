'use strict';
// Run only on an empty Figma Design draft. The importer refuses to overwrite an existing design.
const THEMES={
  Dark:{ground:'090B12',nav:'10131D',panel:'141824',raised:'1D2233',line:'333A55',ink:'F3F5FF',muted:'A8AFC4',accent:'9D87FF',aqua:'65DFD2',onAccent:'141021',positive:'72DFB3'},
  Light:{ground:'F1F4FA',nav:'FFFFFF',panel:'FFFFFF',raised:'E7ECF8',line:'BBC8E0',ink:'152038',muted:'495A75',accent:'5140A9',aqua:'126459',onAccent:'FFFFFF',positive:'12675D'}
};
const BRAND=['9D87FF','65DFD2','F3F5FF','9299AE','090B12','141824'];
const PAGES=['01 · Foundation','02 · Screens','03 · Prototypes & Handoff'];
const SECTIONS=['Visual Concepts','Brand Identity','Design Tokens','Components','App Shell','Dashboard','Wallpapers','Widget Studio','Effects Studio','Windows Customizer','RGB Studio','Profiles','Workshop','Settings & Diagnostics','Motion Prototypes','Responsive Layouts','Developer Handoff'];
const A={nav:['Обзор','Обои','Виджеты','Оформление','Эффекты'],person:['Режимы и профили','RGB-подсветка','Панель запуска','Workshop'],system:['Настройки','Диагностика']};
const shapes={home:'M3 9l7-6 7 6v8H3z M8 17v-6h4v6',wall:'M3 4h14v12H3z M4 14l4-4 3 3 2-2 3 3 M12.5 8h.1',widgets:'M3 4h6v5H3z M11 4h6v5h-6z M3 11h6v5H3z M11 11h6v5h-6z',brush:'M4 13l9-10 3 3-9 10H4z M11 5l3 3',spark:'M10 2l2 5 5 3-5 2-2 6-2-6-5-2 5-3z',modes:'M3 6h14M3 10h14M3 14h14M7 4v4M13 8v4M8 12v4',rgb:'M10 3v2m0 10v2m7-7h-2M5 10H3m12-5l-1 1m-8 8-1 1m10 0-1-1M6 6 5 5 M13 10a3 3 0 1 1-6 0 3 3 0 0 1 6 0z',dock:'M3 5h14v10H3zM6 12h1m2 0h1m2 0h1',work:'M4 6h12l1 10H3zM7 7V4h6v3',settings:'M10 3l2 2 3 1 1 3-1 3-3 1-2 3-2-3-3-1-1-3 1-3 3-1zM10 9h.01',diag:'M3 14h3l2-7 3 7 2-4h4',search:'M13 8a5 5 0 1 1-10 0 5 5 0 0 1 10 0z M12 12l5 5',arrow:'M3 10h13m-4-4 4 4-4 4',close:'M5 5l10 10M15 5 5 15'};
const glyph={Обзор:'home',Обои:'wall',Виджеты:'widgets',Оформление:'brush',Эффекты:'spark','Режимы и профили':'modes','RGB-подсветка':'rgb','Панель запуска':'dock',Workshop:'work',Настройки:'settings',Диагностика:'diag'};
const rgb=h=>({r:parseInt(h.slice(0,2),16)/255,g:parseInt(h.slice(2,4),16)/255,b:parseInt(h.slice(4,6),16)/255});
const clear=[];
const tokens={Dark:{},Light:{}}, metric={}, comp={Dark:{},Light:{}}, icons={Dark:{},Light:{}};
const geom={4:'spacing/04',8:'spacing/08',12:'spacing/12',16:'spacing/16',24:'spacing/24',32:'spacing/32'};
let font='Inter',fonts={};
function useVar(node,key,v){if(!v)return; try{node.setBoundVariable(key,v);}catch(e){if(!/expected|support|scope|field/i.test(String(e)))throw e;}}
function fill(hex){return {type:'SOLID',color:rgb(hex)};}
function paint(theme,key){const p=fill(THEMES[theme][key]);return tokens[theme][key]?figma.variables.setBoundVariableForPaint(p,'color',tokens[theme][key]):p;}
function created(fn){return fn.call(figma);}
function move(parent,n){parent.appendChild(n);return n;}
function rect(parent,name,w,h,t,k,r=0){const n=move(parent,created(figma.createRectangle));n.name=name;n.resize(w,h);n.fills=[paint(t,k)];n.cornerRadius=r;if(metric['R'+r])useVar(n,'cornerRadius',metric['R'+r]);return n;}
function frame(parent,name,w,h,t,k,dir,space=0,pad=0,r=0){const n=move(parent,created(figma.createFrame));n.name=name;n.resize(w,h);n.fills=k?[paint(t,k)]:clear;n.cornerRadius=r;if(metric['R'+r])useVar(n,'cornerRadius',metric['R'+r]);if(dir){n.layoutMode=dir;n.primaryAxisSizingMode='FIXED';n.counterAxisSizingMode='FIXED';n.itemSpacing=space;n.paddingTop=n.paddingRight=n.paddingBottom=n.paddingLeft=pad;for(const key of ['paddingTop','paddingRight','paddingBottom','paddingLeft'])if(metric[pad])useVar(n,key,metric[pad]);if(metric[space])useVar(n,'itemSpacing',metric[space]);}return n;}
function at(n,x,y){n.x=x;n.y=y;return n;}
function txt(p,str,size,t,k='ink',weight='Regular',w=0){const n=move(p,created(figma.createText));n.name=str.slice(0,55);n.fontName=fonts[weight];n.fontSize=size;n.characters=str;n.fills=[paint(t,k)];if(w){n.textAutoResize='HEIGHT';n.resize(w,n.height);}else n.textAutoResize='WIDTH_AND_HEIGHT';return n;}
function opaque(n,t,key='line'){n.strokes=[paint(t,key)];n.strokeWeight=1;n.strokeAlign='INSIDE';return n;}
function chip(p,s,t,selected=false){const n=frame(p,s,112,30,t,selected?'accent':'raised','HORIZONTAL',4,8,8);n.primaryAxisSizingMode='AUTO';n.counterAxisAlignItems='CENTER';txt(n,s,11,t,selected?'onAccent':'muted','Medium');return n;}
function svg(p,key,t,w=18,k='muted'){const v=icons[t][key];if(v&&k==='muted'){const n=move(p,v.createInstance());n.resize(w,w);return n;}const s=THEMES[t][k];const n=figma.createNodeFromSvg('<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 20 20"><path d="'+shapes[key]+'" stroke="#'+s+'" stroke-width="1.5" fill="none" stroke-linecap="round" stroke-linejoin="round"/></svg>');move(p,n);n.name='Icon / '+key;n.resize(w,w);return n;}
function enter(n,label,w){const l=n.findOne(x=>x.type==='TEXT'&&x.name==='Label');if(l){l.characters=label;}if(w)n.resize(w,n.height);return n;}
function button(p,label,t,type='Primary',w=0){const c=comp[t][type];if(c)return enter(move(p,c.createInstance()),label,w);return chip(p,label,t,type==='Primary');}
function tile(p,w,h,t,title,body,eyebrow){const n=opaque(frame(p,title,w,h,t,'panel','VERTICAL',8,16,16),t);if(eyebrow)txt(n,eyebrow,10,t,'aqua','Medium');txt(n,title,19,t,'ink','Semi Bold',w-32);if(body)txt(n,body,12,t,'muted','Regular',w-32);return n;}
function heroArt(p,w,h,t,variant=0){const n=frame(p,'Aurora · vector preview',w,h,t,'panel',null,0,0,16);n.clipsContent=true;
const palettes=[['101431','392B73','286B6B'],['102037','2D5671','527397'],['231D35','885665','ED967F'],['151D31','32528B','A58FDF'],['162D38','3C756F','9B9BEA']];
const [a,b,c]=palettes[variant%palettes.length];
n.fills=[{type:'GRADIENT_LINEAR',gradientTransform:[[0.75,0.65,-0.16],[-0.65,0.75,0.44]],gradientStops:[{position:0,color:{...rgb(a),a:1}},{position:0.65,color:{...rgb(b),a:1}},{position:1,color:{...rgb(c),a:1}}]}];
const waves='<svg xmlns="http://www.w3.org/2000/svg" width="480" height="240" viewBox="0 0 480 240"><g fill="none" stroke="#E0DFFF" opacity=".58"><path d="M-20 174C114 123 102 236 242 129S384 27 512 93"/><path d="M-20 156C121 98 115 207 251 104S398 20 511 72"/><path d="M-20 134C114 74 119 181 263 82S399 7 510 53"/><circle cx="337" cy="111" r="52"/><ellipse cx="337" cy="111" rx="77" ry="31" transform="rotate(-25 337 111)"/></g><path d="M-12 168C146 120 122 223 249 139S385 48 510 98L510 120C389 70 372 77 268 159S111 223 -12 191Z" fill="#6CE4D6" opacity=".35"/><circle cx="368" cy="77" r="3" fill="#F3F5FF"/><circle cx="303" cy="141" r="2" fill="#E0DFFF"/></svg>';
const art=figma.createNodeFromSvg(waves);move(n,art);art.name='Aurora / editable wave paths';art.resize(w,h);
return n;}
function note(parent,title,body,x,y,w=820,h=148){const f=at(tile(parent,w,h,'Dark',title,body,'NEXORA  /  LIQUID AURORA'),x,y);return f;}
function section(page,name,ix,w=3160,h=920){const s=move(page,created(figma.createSection));s.name=name;s.resizeWithoutConstraints?.(w,h);s.x=(ix%2)*(w+96);s.y=Math.floor(ix/2)*(h+96);try{s.fills=[fill('0D1424')];}catch(_){ }return s;}
function label(p,s,t,w){return txt(p,s,12,t,'muted','Medium',w);}
function hrow(p,name,w,h,t,gap=12){return frame(p,name,w,h,t,null,'HORIZONTAL',gap);}
function vcol(p,name,w,h,t,gap=12){return frame(p,name,w,h,t,null,'VERTICAL',gap);}
function monitor(p,w,h,t,name,state){const shell=opaque(frame(p,name,w,h,t,'raised',null,0,0,12),t,state?'aqua':'line');at(heroArt(shell,w-16,h-16,t,state?0:1),8,8);at(chip(shell,name,t,state),12,12);return shell;}
function shell(p,active,t,w=1240,h=760,compact=false){const root=opaque(frame(p,active+' / '+t+(compact?' · compact':' · desktop'),w,h,t,'ground','HORIZONTAL'),t);root.clipsContent=true;
const sw=compact?62:226;const nav=frame(root,'Sidebar',sw,h,t,'nav','VERTICAL',8,compact?12:16);
const logo=hrow(nav,'NEXORA brand',sw-(compact?24:32),48,t,8);logo.counterAxisAlignItems='CENTER';
const mark=frame(logo,'Logo / N',30,30,t,'accent','HORIZONTAL',0,0,8);mark.counterAxisAlignItems='CENTER';mark.primaryAxisAlignItems='CENTER';txt(mark,'N',17,t,'onAccent','Bold');if(!compact){const lab=vcol(logo,'Brand label',115,38,t,2);txt(lab,'NEXORA',15,t,'ink','Bold');txt(lab,'STUDIO',9,t,'aqua','Medium');}
const navi={};
for(const [group,items] of [['СТУДИЯ',A.nav],['ПЕРСОНАЛИЗАЦИЯ',A.person],['СИСТЕМА',A.system]]){
if(!compact)txt(nav,group,9,t,'muted','Medium');
for(const item of items){const row=frame(nav,'Nav / '+item,sw-(compact?24:32),31,t,item===active?'raised':null,'HORIZONTAL',8,compact?9:8,8);row.counterAxisAlignItems='CENTER';svg(row,glyph[item],t,16,item===active?'accent':'muted');if(!compact)txt(row,item,12,t,item===active?'ink':'muted',item===active?'Semi Bold':'Regular');navi[item]=row;}}
if(!compact)txt(nav,'ПРЕДРЕЛИЗ · LOCAL',9,t,'aqua','Medium');
const main=frame(root,'Workspace',w-sw,h,t,null,'VERTICAL',12,compact?16:24);
const mw=w-sw-(compact?32:48);
const top=hrow(main,'Command bar',mw,34,t,8);top.counterAxisAlignItems='CENTER';const command=opaque(frame(top,'Команды и поиск',compact?mw:Math.min(390,mw-170),32,t,'raised','HORIZONTAL',8,8,8),t);command.counterAxisAlignItems='CENTER';svg(command,'search',t,15);txt(command,'Поиск действий и разделов',12,t,'muted');if(!compact)chip(command,'Ctrl + K',t);
const ttl=vcol(main,'Page heading',mw,60,t,4);txt(ttl,'NEXORA STUDIO  /  LIQUID AURORA',9,t,'aqua','Medium');txt(ttl,active,30,t,'ink','Bold');
return {root,main,mw,nav:navi};
}
function dash(p,t,w,h,sm){const z=shell(p,'Обзор',t,w,h,sm);const {main,mw}=z;
const intro=vcol(main,'Overview description',mw,26,t);label(intro,'Рабочее пространство под твоим контролем',t,mw);
const top=opaque(frame(main,'Интерактивная сцена / работа с мониторами',mw,sm?248:322,t,'panel','VERTICAL',10,16,16),t);
const head=hrow(top,'Display toolbar',mw-32,32,t,8);head.counterAxisAlignItems='CENTER';txt(head,'Мои экраны',19,t,'ink','Semi Bold');chip(head,'Схема · не снимок',t);const stage=hrow(top,'Display layout',mw-32,sm?115:183,t,12);stage.counterAxisAlignItems='CENTER';
const mW=Math.floor((mw-72)*.57);
monitor(stage,mW,sm?95:152,t,'Экран 1 · основной',true);
monitor(stage,Math.floor((mw-72)*.34),sm?76:118,t,'Экран 2',false);
const controls=hrow(top,'Display actions',mw-32,38,t,8);
z.primary=button(controls,'Открыть эффекты',t);
z.secondary=button(controls,'Библиотека обоев',t,'Secondary');
const pane=hrow(main,'Bento / quick status',mw,153,t,12);const t1=Math.floor(mw*.43),t2=Math.floor(mw*.28);
const wp=tile(pane,t1,132,t,'Обои и медиа','PNG, GIF и MP4 в отдельных предпросмотрах. Никаких скрытых изменений Windows.','МЕДИА');
const wdg=tile(pane,t2,132,t,'Виджеты','Редактор сетки и раскладки.','РАБОЧИЙ СТОЛ');
if(!sm)tile(pane,mw-t1-t2-24,132,t,'Эффекты','Локальный предпросмотр.','ДВИЖЕНИЕ');
return z;}
function media(p,t,w,h){const z=shell(p,'Обои',t,w,h),{main,mw}=z;
const tools=hrow(main,'Фильтры и действия',mw,36,t,8);chip(tools,'Все · PNG',t,true);chip(tools,'GIF',t);chip(tools,'MP4',t);button(tools,'Добавить PNG',t);
const b=hrow(main,'Library gallery and selection inspector',mw,482,t,16);
const pw=Math.floor(mw*.62), rw=mw-pw-16, gallery=frame(b,'Галерея · концепт',pw,482,t,'panel','VERTICAL',12,16,16);txt(gallery,'Мои изображения',18,t,'ink','Semi Bold');
label(gallery,'В галерее отображаются локальные копии и примеры интерфейса.',t,pw-32);
const cw=Math.floor((pw-44)/2);
[['Северная волна','Синяя дымка'],['Тихий закат','Зимняя ночь']].forEach((arr,i)=>{
const row=hrow(gallery,'Media row',pw-32,151,t,12);
arr.forEach((s,j)=>{const a=opaque(frame(row,s,cw,151,t,'raised','VERTICAL',7,8,12),t);heroArt(a,cw-16,91,t,i*2+j);txt(a,s,12,t,'ink','Semi Bold');label(a,'PNG  ·  Локально',t,cw-16);});});
const inspector=frame(b,'Предпросмотр и свойства',rw,462,t,'panel','VERTICAL',11,16,16);txt(inspector,'Предпросмотр',18,t,'ink','Semi Bold');heroArt(inspector,rw-32,134,t);txt(inspector,'Северная волна',16,t,'ink','Semi Bold');label(inspector,'Экран 1 · Вписать целиком. Системные обои не меняются.',t,rw-32);button(inspector,'Вписать целиком',t,'Secondary');button(inspector,'Запомнить для экрана',t);
return z;}
function widgets(p,t,w,h){const z=shell(p,'Виджеты',t,w,h),{main,mw}=z;const b=hrow(main,'Библиотека · холст · свойства',mw,482,t,12);const l=172,r=223,m=mw-l-r-24;
const lib=frame(b,'Библиотека',l,482,t,'panel','VERTICAL',8,16,16);txt(lib,'Библиотека',17,t,'ink','Semi Bold');['Часы','Заметка','Таймер','Показатели'].forEach(s=>button(lib,s,t,'Secondary',l-32));
const canvas=frame(b,'Холст / рабочая поверхность',m,482,t,'panel','VERTICAL',10,16,16);txt(canvas,'Раскладка',17,t,'ink','Semi Bold');const a=frame(canvas,'Предпросмотр рабочих виджетов',m-32,325,t,'raised',null,0,0,12);
const card1=at(frame(a,'Часы / выбранный',m-60,99,t,'panel','VERTICAL',4,12,12),12,12);opaque(card1,t,'accent');txt(card1,'15:40',29,t,'ink','Bold');label(card1,'Вторник, 8 декабря',t,m-86);
const card2=at(frame(a,'Заметка',m-60,125,t,'panel','VERTICAL',8,12,12),12,125);txt(card2,'Заметка',15,t,'ink','Semi Bold');label(card2,'Набросок рабочего пространства',t,m-84);button(canvas,'Открыть часы отдельно',t,'Secondary');
const side=frame(b,'Параметры',r,482,t,'panel','VERTICAL',10,16,16);txt(side,'Настройки часов',17,t,'ink','Semi Bold');['Размер  ·  3×2','Угол  ·  Сверху справа','Прозрачность  ·  88%','Скругление  ·  12'].forEach(s=>button(side,s,t,'Secondary',r-32));button(side,'Сохранить раскладку',t);
return z;}
function effects(p,t,w,h){const z=shell(p,'Эффекты',t,w,h),{main,mw}=z;const b=hrow(main,'Сцена и параметры',mw,352,t,16), rw=270,lw=mw-rw-16;
const area=frame(b,'Предпросмотр сцены',lw,352,t,'panel','VERTICAL',9,16,16);const topl=hrow(area,'Preview toolbar',lw-32,32,t,8);txt(topl,'Северное сияние',19,t,'ink','Semi Bold');chip(topl,'Только предпросмотр',t);heroArt(area,lw-32,231,t);z.primary=button(area,'Запустить предпросмотр',t);
const ctl=frame(b,'Параметры сцены',rw,352,t,'panel','VERTICAL',10,16,16);txt(ctl,'Движение',18,t,'ink','Semi Bold');label(ctl,'Качество анимации',t,rw-32);['Экономный · 15 FPS','Баланс · 20 FPS','Плавный · 30 FPS'].forEach((s,i)=>button(ctl,s,t,i===1?'Primary':'Secondary',rw-32));label(ctl,'Реакция на курсор и звук · отключены',t,rw-32);
const cards=hrow(main,'Библиотека сцен',mw,145,t,12),cw=Math.floor((mw-24)/3);
[['Дождь за стеклом',1],['Зимняя ночь',3],['Неоновые частицы',4]].forEach(([s,j])=>{const f=frame(cards,s,cw,138,t,'panel','VERTICAL',8,8,12);heroArt(f,cw-16,91,t,j);txt(f,s,12,t,'ink','Semi Bold',cw-16);});
return z;}
function custom(p,t,w,h){const z=shell(p,'Оформление',t,w,h),{main,mw}=z;
const pair=hrow(main,'Appearance and dock preview',mw,385,t,14), lw=Math.floor(mw*.57), rw=mw-lw-14;
const c=tile(pair,lw,380,t,'Тема и акцент','Изменения видны в интерфейсе NEXORA. Настройки Windows не меняются.','ВНЕШНИЙ ВИД');
const opt=hrow(c,'Themes',lw-32,32,t,6);['Система','Тёмная','Светлая'].forEach((x,i)=>chip(opt,x,t,i===1));
const preview=frame(c,'Тема / образец',lw-32,139,t,'raised',null,0,0,12);at(heroArt(preview,lw-48,123,t,4),8,8);
const ac=hrow(c,'Палитра акцентов',lw-32,30,t,8);BRAND.slice(0,4).forEach(color=>{const r=rect(ac,'Акцент #'+color,28,28,t,'accent',8);r.fills=[fill(color)];});
const d=tile(pair,rw,380,t,'Панель запуска','Независимая панель. Системную панель задач и меню «Пуск» не заменяет.','DOCK');const dock=frame(d,'Плавающая панель',rw-32,61,t,'raised','HORIZONTAL',12,12,12);['home','wall','widgets','search'].forEach(k=>svg(dock,k,t,28,'accent'));button(d,'Открыть панель',t);button(d,'Настройки Windows',t,'Secondary');return z;}
function rgbstudio(p,t,w,h){const z=shell(p,'RGB-подсветка',t,w,h),{main,mw}=z;
const b=hrow(main,'Demo and inventory',mw,435,t,12),rw=268,lw=mw-rw-12;
const d=tile(b,lw,420,t,'RGB-сцена','Демонстрационный предпросмотр — не отправляет команды устройствам.','ДЕМО • ЛОКАЛЬНО');
const stage=frame(d,'Стилизованная рабочая станция',lw-32,218,t,'raised',null,0,0,12);
const kw=Math.min(325,lw-120),board=at(frame(stage,'Клавиатура',kw,110,t,'nav',null,0,0,12),18,39);opaque(board,t,'accent');
const kw1=Math.floor((kw-36)/11)-2;for(let i=0;i<5;i++)for(let j=0;j<11;j++){const k=at(rect(board,'Клавиша '+i+'/'+j,kw1,12,t,(j%4===0)?'aqua':'accent',3),13+j*(kw1+2),13+i*17);k.opacity=.47+((i+j)%3)*.17;}
const mouse=at(frame(stage,'Мышь',47,77,t,'nav',null,0,0,16),36+kw,58);opaque(mouse,t,'aqua');at(rect(mouse,'Световая зона',5,24,t,'aqua',3),22,17);
const caps=hrow(d,'Палитры',lw-32,36,t,6);['Aurora','Мята','Тёплый'].forEach((s,i)=>chip(caps,s,t,i===0));label(d,'Яркость предпросмотра · 75%',t,lw-32);
const right=tile(b,rw,420,t,'Локальные устройства','Без оборудования доступен только демонстрационный режим.','OPENRGB · ЧТЕНИЕ');button(right,'Проверить OpenRGB',t,'Secondary');return z;}
function profiles(p,t,w,h){const z=shell(p,'Режимы и профили',t,w,h),{main,mw}=z;
const row=hrow(main,'Быстрые профили',mw,240,t,12),cw=Math.floor((mw-24)/3);
[['Игровой','Gaming',0],['Рабочий','Work',1],['Ночной','Night',3]].forEach(([name,en,i],j)=>{const c=frame(row,name,cw,226,t,'panel','VERTICAL',8,12,16);opaque(c,t,j===0?'accent':'line');heroArt(c,cw-24,108,t,i);txt(c,name,18,t,'ink','Semi Bold');label(c,en+'  ·  Предпросмотр',t,cw-24);});
const d=tile(main,mw,184,t,'Что изменится','Проверка локального профиля. Автоматическое правило не запускается из предпросмотра.','ДЕТАЛИ ПРОФИЛЯ');
const a=hrow(d,'Profile controls',mw-32,38,t,8);button(a,'Применить профиль',t);button(a,'Вернуть предыдущий',t,'Secondary');button(a,'Импорт',t,'Secondary');return z;}
function workshop(p,t,w,h){const z=shell(p,'Workshop',t,w,h),{main,mw}=z;
const r=hrow(main,'Поиск и доступность',mw,42,t,8);chip(r,'Офлайн-каталог',t,true);chip(r,'Все категории',t);chip(r,'Совместимые',t);
const c=hrow(main,'Карточки примеров',mw,262,t,12),cw=Math.floor((mw-24)/3);
[['Северная волна','Обои',0],['Тихий режим','Профили',3],['Часы Studio','Виджеты',1]].forEach(([name,cat,i])=>{const t1=frame(c,name,cw,254,t,'panel','VERTICAL',9,12,16);heroArt(t1,cw-24,126,t,i);txt(t1,name,16,t,'ink','Semi Bold');label(t1,cat+' · Встроенный пример',t,cw-24);button(t1,'Детали',t,'Secondary');});tile(main,mw,134,t,'Работает без сети','Карточки демонстрируют формат каталога. Скачивания, счётчики и установка не имитируются.','ДОСТУПНОСТЬ');return z;}
function settings(p,t,w,h){const z=shell(p,'Настройки',t,w,h),{main,mw}=z;const options=hrow(main,'Настройки и диагностика',mw,429,t,14),l=Math.floor(mw*.55),r=mw-l-14;
const a=tile(options,l,420,t,'Приложение','Тема, внешний вид и движение интерфейса.', 'НАСТРОЙКИ');const row=hrow(a,'Motion presets',l-32,32,t,6);['Off','Minimal','Balanced','Cinematic'].forEach((s,i)=>chip(row,s,t,i===2));
label(a,'Уменьшение движения Windows всегда имеет приоритет.',t,l-32);button(a,'Уменьшить движение',t,'Secondary');button(a,'Применить настройки',t);
const b=tile(options,r,420,t,'Диагностика','Место для проверяемых показателей, ошибок и локальных сведений.','СИСТЕМА');['Сборка · 1.0.0','Профиль · локальный','Память · нет замера','Загрузка CPU · нет замера'].forEach(s=>button(b,s,t,'Secondary',r-32));return z;}
function createTokens(){
 for(const [t,palette] of Object.entries(THEMES)){
   const col=figma.variables.createVariableCollection('Liquid Aurora / '+t);
   const id=col.defaultModeId;col.renameMode(id,t);
   for(const [key,value] of Object.entries(palette)){
      const v=figma.variables.createVariable('color/'+key,col,'COLOR');
      v.scopes=['FRAME_FILL','SHAPE_FILL','TEXT_FILL','STROKE_COLOR'];v.setValueForMode(id,rgb(value));
      tokens[t][key]=v;
   }
 }
 const col=figma.variables.createVariableCollection('Liquid Aurora / Geometry'), id=col.defaultModeId;
 for(const [n,name] of Object.entries(geom)){
   const v=figma.variables.createVariable(name,col,'FLOAT');v.scopes=['GAP'];v.setValueForMode(id,+n);metric[n]=v;
 }
 for(const n of [8,12,16,24]){
   const v=figma.variables.createVariable('radius/'+n,col,'FLOAT');v.scopes=['CORNER_RADIUS'];v.setValueForMode(id,n);metric['R'+n]=v;
 }
}
function createSystem(s,t,baseY){
 for(const [i,[set,states]] of Object.entries([['Button', ['Default','Hover','Pressed','Disabled']],['Secondary',['Default','Hover','Focus','Disabled']]])){
   const variants=[];
   for(const [ix,state] of Object.entries(states)){
     const n=move(s,created(figma.createComponent));n.name='State='+state;n.layoutMode='HORIZONTAL';n.resize(175,36);n.primaryAxisSizingMode='FIXED';n.counterAxisSizingMode='FIXED';n.counterAxisAlignItems='CENTER';n.primaryAxisAlignItems='CENTER';n.cornerRadius=8;useVar(n,'cornerRadius',metric.R8);
     const role=set==='Button'?'accent':'raised';n.fills=[paint(t,role)];
     if(state==='Focus'||state==='Hover')opaque(n,t,'aqua');
     if(state==='Pressed')n.opacity=.86;if(state==='Disabled')n.opacity=.45;
     const l=txt(n,set==='Button'?'Главное действие':'Второе действие',12,t,set==='Button'?'onAccent':'ink','Semi Bold');l.name='Label';
     at(n,32+190*(+ix),baseY+62*(+i));variants.push(n);
   }
   const v=figma.combineAsVariants(variants,s);v.name=t+'/'+set;v.description='Цвет и скругление связаны с локальными токенами; состояние меняется в Figma.';
   comp[t][set==='Button'?'Primary':'Secondary']=variants[0];
 }
 const iconLabel=at(txt(s,'Icon family  /  '+t,16,t,'ink','Semi Bold'),32,baseY+136);
 Object.keys(shapes).forEach((key,i)=>{
   const node=move(s,created(figma.createComponent));node.name=t+'/Icon/'+key;node.resize(24,24);node.fills=[];
   at(node,32+i*43,baseY+170);
   at(svg(node,key,t,20),2,2);
   icons[t][key]=node;
 });
}
function tokenBoard(s){
 const board=at(frame(s,'Semantic color samples',1100,430,'Dark','ground','HORIZONTAL',24,24,16),26,28);
 for(const t of ['Dark','Light']){
   const p=frame(board,t+' / semantic roles',501,383,t,'panel','VERTICAL',8,16,16);
   txt(p,t,22,t,'ink','Bold');
   for(const [k,v] of Object.entries(THEMES[t])){
     const row=hrow(p,k,465,24,t,10);
     opaque(rect(row,k,48,20,t,k,6),t);
     txt(row,'color/'+k,12,t,'ink','Medium');txt(row,'#'+v,12,t,'muted');
   }
 }
 note(s,'Шкала компоновки','4 / 8 / 12 / 16 / 24 / 32 px · скругления 8 / 12 / 16 / 24 px · роли текста: 09 / 12 / 16 / 19 / 30 px.',1160,28,760,140);
}
function specBoards(s,kind){
 const facts={
  motion:[['Переход между страницами','200–280 мс. Переключение можно прервать; возвращаемся к неподвижным значениям Opacity 1 и Translation 0.'],['Появление сцены','400–650 мс, один раз. Не блокирует действие. Декоративные слои не рекурсивно запускаются на старте.'],['Reduce Motion','Системный запрет движения, высокая контрастность и защищённый режим важнее дизайн-профиля.'],['Микровзаимодействия','Наведение 100–150 мс, нажатие 80–120 мс, переключатель 150–220 мс.']],
  responsive:[['Desktop · 1240 × 760','220–226 px — сайдбар. Контекст виден рядом с основным холстом.'],['Compact · 900 × 690','Сайдбар-свертка в иконки. Действия и статус остаются доступны.'],['Windows 10 · 200%','Проверять ширину логической области, а не физическое разрешение. Панели могут прокручиваться независимо.'],['Доступность','Клавиатура, видимый фокус, системные цвета в режиме контрастности, корректное чтение UI Automation.']],
  handoff:[['Композиция','WPF, без зависимости от Electron. Контрольные точки: real-window снимки и прототип Figma — не одно и то же.'],['Движение','RenderTransform и Opacity. Стабильная статическая раскладка; отсутствие фонового цикла.'],['Данные','Отличаем расположение экранов, встроенные образцы и физические устройства. Активный системный статус не имитируется.'],['Проверки выпуска','Windows 10 22H2 — основной целевой клиент. Офлайн, сохранение, навигация, ограничения движения и чистое удаление.']]
 }[kind];
 facts.forEach(([a,b],i)=>note(s,a,b,26+(i%2)*780,26+Math.floor(i/2)*164,740,144));
}
async function link(n,to,motion=true){
 if(!n||!to||typeof n.setReactionsAsync!=='function')return false;
 try{await n.setReactionsAsync([{trigger:{type:'ON_CLICK'},actions:[{type:'NODE',destinationId:to.id,navigation:'NAVIGATE',transition:motion?{type:'SMART_ANIMATE',duration:.24,easing:{type:'EASE_OUT'}}:null,preserveScrollPosition:false}]}]);return n.reactions.length>0;}catch(e){console.warn('Прототип: '+String(e));return false;}
}
async function run(){
 const initial=figma.root.children;
 if(initial.length!==1)throw new Error('Создай пустой черновик Figma Design: импорт не изменяет существующие страницы.');
 const first=initial[0];
 await figma.setCurrentPageAsync(first);
 if(first.children.length!==0 || (await figma.variables.getLocalVariableCollectionsAsync()).length!==0)
   throw new Error('Черновик не пустой. Импорт остановлен без изменений.');
 const available=await figma.listAvailableFontsAsync();
 const f=(family,style)=>available.some(x=>x.fontName.family===family&&x.fontName.style===style);
 font=f('Segoe UI','Regular')?'Segoe UI':'Inter';
 for(const wt of ['Regular','Medium','Semi Bold','Bold']){
   const style=f(font,wt)?wt:wt==='Semi Bold'&&f(font,'Semibold')?'Semibold':'Regular';
   fonts[wt]={family:font,style};await figma.loadFontAsync(fonts[wt]);
 }
 createTokens();
 first.name=PAGES[0];
 const page2=figma.createPage();page2.name=PAGES[1];
 const page3=figma.createPage();page3.name=PAGES[2];
 const sec={};
 for(const [page,list] of [[first,SECTIONS.slice(0,4)],[page2,SECTIONS.slice(4,14)],[page3,SECTIONS.slice(14)]]){
   await figma.setCurrentPageAsync(page);
   for(const [i,name] of list.entries())sec[name]=section(page,name,i,3160,page===page3?1980:920);
 }
 await figma.setCurrentPageAsync(first);
 const v=sec['Visual Concepts'];note(v,'Liquid Aurora','Тёмная студия с мягким свечением, слоями глубины и контролируемым движением. Один акцент и спокойная палитра.',26,26);
 [0,1,2].forEach((i)=>{const a=at(heroArt(v,523,300,'Dark',i),26+i*548,205);a.name=['Liquid Aurora','Glacier','Warm Signal'][i];});
 const brand=sec['Brand Identity'];note(brand,'NEXORA STUDIO','Знак N, геометричная типографика, короткие подписи, спокойные оттенки поверхностей. Не имитирует системный Mica.',26,26);
 const bb=at(frame(brand,'NEXORA mark / editable',620,206,'Dark','panel','HORIZONTAL',24,24,24),26,205);bb.counterAxisAlignItems='CENTER';
 const bm=frame(bb,'N symbol',96,96,'Dark','accent','HORIZONTAL',0,0,24);bm.counterAxisAlignItems='CENTER';bm.primaryAxisAlignItems='CENTER';txt(bm,'N',54,'Dark','onAccent','Bold');
 const bn=vcol(bb,'Wordmark',355,87,'Dark',4);txt(bn,'NEXORA',48,'Dark','ink','Bold');txt(bn,'STUDIO  /  LIQUID AURORA',13,'Dark','aqua','Medium');
 tokenBoard(sec['Design Tokens']);
 createSystem(sec.Components,'Dark',34);createSystem(sec.Components,'Light',295);
 await figma.setCurrentPageAsync(page2);
 const pairs=[
  ['App Shell',(p,t,w,h)=>shell(p,'Обзор',t,w,h)],
  ['Dashboard',dash],['Wallpapers',media],['Widget Studio',widgets],['Effects Studio',effects],
  ['Windows Customizer',custom],['RGB Studio',rgbstudio],['Profiles',profiles],['Workshop',workshop],['Settings & Diagnostics',settings]];
 const index={};
 for(const [name,fn] of pairs){
  const s=sec[name];let x=26;
  for(const t of ['Dark','Light']){
    const z=fn(s,t,1240,760,false);at(z.root,x,26);
    index[t+name]=z;x+=1240+32;
  }
 }
 await figma.setCurrentPageAsync(page3);
 const mp=sec['Motion Prototypes'];specBoards(mp,'motion');
 const pa=dash(mp,'Dark',1240,760,false),pb=effects(mp,'Dark',1240,760);
 at(pa.root,26,372);at(pb.root,1298,372);mp.resizeWithoutConstraints(3160,1980);
 const ra=dash(mp,'Light',900,690,true),rb=effects(mp,'Light',1010,690);
 ra.root.name='Reduce Motion · обзор';rb.root.name='Reduce Motion · эффекты';at(ra.root,26,1190);at(rb.root,962,1190);
 const edges=[await link(pa.primary,pb.root),await link(pa.nav['Эффекты'],pb.root),await link(pb.nav['Обзор'],pa.root),await link(ra.primary,rb.root,false),await link(rb.nav['Обзор'],ra.root,false)];
 for(const t of ['Dark','Light']){
   const qs=index[t+'Dashboard'];const ww=index[t+'Wallpapers'];const fx=index[t+'Effects Studio'];
   // Direct links between screen sections preserve editable instances and platform flow.
   edges.push(await link(qs.primary,fx.root),await link(qs.secondary,ww.root),await link(fx.nav['Обзор'],qs.root),await link(ww.nav['Обзор'],qs.root));
 }
 const re=sec['Responsive Layouts'];specBoards(re,'responsive');re.resizeWithoutConstraints(3160,1980);
 at(dash(re,'Dark',1240,760,false).root,26,372);at(dash(re,'Light',900,690,true).root,1310,372);
 specBoards(sec['Developer Handoff'],'handoff');
 await figma.setCurrentPageAsync(page2);figma.viewport.scrollAndZoomIntoView([index.DarkDashboard.root]);
 const summary={pages:figma.root.children.length,sections:Object.keys(sec).length,themeScreens:pairs.length*2,responsive:2,motionLinks:edges.filter(Boolean).length,variables:(await figma.variables.getLocalVariablesAsync()).length,dashboard:index.DarkDashboard.root.id,prototype:pa.root.id};
 console.log('NEXORA Figma',JSON.stringify(summary));figma.closePlugin('NEXORA Studio: '+summary.sections+' разделов, '+summary.themeScreens+' экранов, '+summary.motionLinks+' связей.');
 return summary;
}
if(typeof module!=='undefined')module.exports={run,SECTIONS,THEMES};
if(typeof figma!=='undefined'&&!globalThis.__NEXORA_TEST__)run().catch(e=>{console.error(e);figma.closePlugin('Не удалось импортировать: '+String(e.message??e).slice(0,130));});
