'use strict';
const {createApp,ref,computed,onMounted,onUnmounted} = Vue;
const {tags,slots,job,amp,labels,canOperate,parse,int,request,verifyTarget,craftText,itemGrant,splitGrantMails,loadout,classify,journal,pending,contractTypes,mailIdList} = GM110;
const charPages = ['home','give','money','points','kit','items','quest','ops'];
const pages = [
  ['home','角色总览','M3 20v-2a6 6 0 0 1 6-6h3a6 6 0 0 1 6 6v2M15 6a4 4 0 1 1-8 0 4 4 0 1 1 8 0M19 8h4m-2-2v4'],
  ['give','物品发放','M3 8h18v4H3zM5 12v9h14v-9M12 8v13M12 8c-1-8-10-6-6-2 1 1 3 2 6 2 1-8 10-6 6-2-1 1-3 2-6 2'],
  ['money','点券与金币','M20 7H4a2 2 0 0 1 0-4h13v4M2 5v14a2 2 0 0 0 2 2h16v-5M20 7v4M22 11h-6a2.5 2.5 0 0 0 0 5h6zM17 13.5h.1'],
  ['points','SP / TP','M12 2a7 7 0 1 0 0 14 7 7 0 0 0 0-14M12 6v6M9 9h6M8 18h8M10 18v3M14 18v3'],
  ['kit','一键毕业','M12 2l8 3v7c0 4-4 8-8 10-4-2-8-6-8-10V5zM8 11l3 3 5-6'],
  ['items','物品编辑','M3 4h7v7H3zM14 4h7v7h-7zM3 15h7v6H3zM14 21l1-3 5-5 2 2-5 5z'],
  ['quest','任务管理','M5 4h14v17H5zM9 2h6v4H9zM8 11l2 2 5-5M8 17h8'],
  ['ops','角色维护','M12 3a4 4 0 1 0 0 8 4 4 0 0 0 0-8M4 21v-2a6 6 0 0 1 6-6h4a6 6 0 0 1 6 6v2M19 8v4M17 10h4'],
  ['online','在线与公告','M4 5h16v12H4zM8 21h8M12 17v4M7 10h4M7 13h7'],
  ['activities','活动管理','M4 6h16v14H4zM4 10h16M8 3v4M16 3v4M8 15h3M13 15h3'],
  ['audit','服务端审计','M6 3h9l4 4v14H6zM15 3v4h4M9 12h7M9 16h5'],
  ['fake','在线假人','M12 3a4 4 0 1 0 0 8 4 4 0 0 0 0-8M4 21v-2a6 6 0 0 1 6-6h4a6 6 0 0 1 6 6v2M19 8v4M17 10h4'],
  ['history','操作记录','M3 12a9 9 0 1 1 2 6M3 5v7h6M12 7v6l4 2']
];
const colors=['普通','高级','稀有','神器','史诗','勇者','传说','神话'];
const fmt=n=>n==null?'—':Number(n).toLocaleString('zh-CN');
const time=ts=>new Date(ts).toLocaleString('zh-CN',{hour12:false});
const locNames={0:'背包',2:'个人仓库',3:'穿戴中',7:'快捷栏',12:'账号仓库',44:'账号材料',45:'共用材料',46:'护石',47:'未央',49:'扩展仓库'};
const defaultCraft=()=>({reinforcement:0,forge:0,amplificationType:0,amplificationValue:1,qualityPercent:100});
const presetIds=[101001075,100090827,100190750,100140804,100240752,100290786,100313427,100301703,100323297,100345839,100353982,100390894];
const weapons=[101001075,102010879,104000854,106030905,108000797,104000854,109000751,102010879,106030905,101011250,106040778,101031118,101031118,114000449,108000797,116000339,117010194];
const editorTabs=['背包','仓库','宠物','装扮','已穿戴'];
const notice=(e)=>e.message||String(e);
const craftPanel={props:['value','weapon'],template:'#craft-panel'};
createApp({
  components:{craftPanel},
  setup(){
    const status=ref({}),roles=ref([]),online=ref([]),ins=ref(null),selected=ref(null),search=ref(''),onlyOnline=ref(false);
    const page=ref('home'),busy=ref(false),refreshing=ref(false),loading=ref(false),error=ref(''),detailError=ref(''),info=ref('');
    const onlineKnown=ref(false),lastSync=ref(null),chapters=ref([]),chapter=ref(''),records=ref([]),dialog=ref(null),confirm=ref(false);
    const target=computed(()=>roles.value.find(r=>r.characterId===selected.value));
    const onMap=computed(()=>new Map(online.value.filter(r=>r.characterId).map(r=>[r.characterId,r])));
    const currentOnline=computed(()=>onMap.value.get(selected.value));
    const visible=computed(()=>roles.value.filter(r=>(!onlyOnline.value||onMap.value.has(r.characterId))&&
      [r.name,r.characterId,r.account,job(r.job)].join(' ').toLowerCase().includes(search.value.trim().toLowerCase())));
    const ready=computed(()=>canOperate(status.value));
    const pendingNum=computed(()=>records.value.filter(pending).length);
    const heading=computed(()=>pages.find(p=>p[0]===page.value)[1]);
    const needsCharacter=computed(()=>charPages.includes(page.value));
    const giveSplit=computed(()=>{
      const x=item.value;if(!x)return '';
      const n=Number(count.value);if(!Number.isSafeInteger(n)||n<1)return '';
      try{
        const parts=splitGrantMails(x,n);
        if(parts.length<=1)return '';
        const per=x.kind==='equipment'?'1 件':fmt(Math.min(x.stackLimit||1,1000000))+' 件';
        const unit=x.kind==='equipment'?'件':'个';
        return `共 ${fmt(n)} ${unit}，将自动拆分为 ${parts.length} 封邮件（每封 ${per}）`;
      }catch(e){return '';}
    });
    const category=ref(''),term=ref(''),tag=ref(''),rarity=ref(-1),minimum=ref(''),results=ref([]),total=ref(0),offset=ref(0),looking=ref(false);
    const item=ref(null),count=ref(1),craft=ref(defaultCraft()),currency=ref('credit'),amount=ref(''),sender=ref('运营中心'),mailTitle=ref('');
    const plan=ref({}),resolved=ref([]),planName=ref(''),defaults=ref([]),preset=ref(''),kitStats=ref(defaultCraft());
    const container=ref('背包'),filter=ref(''),picked=ref(null),change=ref({}),reason=ref('');
    const points=ref({sp:0,tp:0});
    const noticeTarget=ref(0),noticeText=ref('');
    const activities=ref([]),activitiesLoading=ref(false),activityFilter=ref('all'),activityBusy=ref(false);
    const opsKind=ref('RestoreFatigue'),contractType=ref(22),contractDays=ref(30),mailIds=ref(''),forceDelete=ref(false),wallet=ref({ceraDelta:0,goldDelta:0,coinDelta:0});
    const audit=ref({total:0,entries:[]}),auditOffset=ref(0),auditLimit=50,auditLoading=ref(false),auditFilters=ref({account:'',action:'',q:''});
    const fakePlayers=ref([]),fakeLoading=ref(false),fakeBusy=ref(false),fakeEditing=ref(false),fakeGlobalEnabled=ref(true),fakeGlobalBusy=ref(false);
    const fakeBlank=()=>({id:0,name:'',job:0,level:110,growType:0x33,channelId:19,town:38,area:0,x:520,y:230,direction:5,enabled:true,moveEnabled:true,moveRadius:120,moveSpeed:100,moveIntervalMs:400,chatEnabled:true,chatMessages:[],chatIntervalMs:15000,equipmentTemplateIds:[],avatarTemplateIds:[],kind:'Stand',waypoints:[],pixelsPerSecond:120,speed:100,machineLevel:1,fee:0});
    const fakeEquipText=ref(''),fakeAvatarText=ref(''),fakeWaypointsText=ref('');
    const fakeKinds=[['Stand','站街（固定坐标）'],['Stroll','巡街（按路点移动）'],['Disassembler','分解机（站街开店）']];
    const fakeEquipPresets=[['全套吞噬本源+毕业防具',[101001075,100090827,100190750,100140804,100240752,100290786,100313427,100301703,100323297,100345839,100353982,100390894]],['100级明慧套',[101000849,100050867,100150738,100100768,100200712,100250730,100312764,100301054,100322643,100345170,100353331,100390258]],['最高天套',[101000856,100050885,100150756,100100786,100200730,100250748,100312830,100301120,100322709,100345236,100353397,100390324]],['仅武器',[101001075]]];
    const fakeAvatarPresets=[['无额外装扮',[]],['鬼剑士默认套',[39278,39400,40600,41000,41800,42200]],['格斗家默认套',[43400,44600,45000,45800,46200]],['神枪手默认套',[47400,48426,48600,49000,49800,50200]],['魔法师默认套',[51265,51400,52600,53000,53800,54200]],['光职者默认套',[55400,55820,56600,57000,57800,58200]],['暗夜使者默认套',[1720000,1730000,1750000,1760000,1770000,1790000,1800000]]];
    const fakeForm=ref(fakeBlank()),fakeMessagesText=ref(''),fakeSayId=ref(0),fakeSayText=ref('');
    const fakeChannels=[[11,'贝尔玛尔公国'],[12,'凡内斯王国'],[13,'第七帝国'],[14,'魔界'],[15,'德洛斯帝国'],[16,'瓦哈伊特'],[19,'神界'],[17,'神界（高级地下城）'],[36,'交易 - 拍卖行']];
    const fakeJobs=['男鬼剑士','女格斗家','男神枪手','女魔法师','男圣职者','女神枪手','暗夜使者','男格斗家','男魔法师','黑暗武士','缔造者','女鬼剑士','守护者','魔枪士','女圣职者','枪剑士','弓箭手'];
    const auditLabels={grant:'邮件发放',credit:'点券充值','quest-chapter':'主线定位',maintenance:'角色维护',ItemMail:'物品邮件',GoldMail:'金币邮件',WeiyangMail:'未央定制玉',EditItem:'物品编辑',SetSkillPoints:'SP/TP',RestoreFatigue:'恢复疲劳',SetContract:'账号契约',DeleteMails:'清理邮件',WalletDelta:'货币增减',Notice:'在线公告',Kick:'踢下线',Activity:'活动管理',FakePlayer:'在线假人',FakePlayerDelete:'删除假人',FakePlayerSay:'假人发言',FakePlayerGlobal:'假人全局开关',Credit:'点券充值'};
    let serial=0,findSerial=0,inspectSerial=0,planSerial=0,onlineTimer=null,onlinePolling=false;
    async function api(path, body, raw=false) {
      if(location.protocol==='file:')throw Error('请使用 110CN GM 启动入口连接管理后台');
      const ctrl=new AbortController(), timer=setTimeout(()=>ctrl.abort(),45000);
      try{
        const response=await fetch('/api/s9a1/'+path,{method:body?'POST':'GET',cache:'no-store',redirect:'error',
          signal:ctrl.signal,headers:body?{'Content-Type':'application/json','X-GM-Token':status.value.token}:{},
          body:body?JSON.stringify(body):undefined});
        const data=parse(await response.text());
        if(raw)return [response.ok,data];
        if(!response.ok)throw Error(data.error||'接口暂不可用');
        return data;
      }finally{clearTimeout(timer)}
    }
    function tell(msg){info.value=msg}
    function fail(e){error.value=notice(e)}
    function historyRead(){try{records.value=journal(localStorage).filter(r=>r.db===status.value.databaseId)}catch(e){fail(e)}}
    function go(id) {
      if(busy.value||dialog.value)return;
      page.value=id; error.value='';info.value='';
      if(id==='give'&&!results.value.length)lookup(0);
      if(id==='kit'&&!plan.value.weapon)newPlan();
      if(id==='history')historyRead();
      if(id==='online')refreshOnline();
      if(id==='activities')loadActivities();
      if(id==='audit')loadAudit(0);
      if(id==='fake')loadFakePlayers();
      if(!charPages.includes(id)){detailError.value=''}
      if(charPages.includes(id)&&!target.value&&roles.value.length){select(roles.value[0].characterId)}
      else if(charPages.includes(id)&&!target.value&&ready.value&&!refreshing.value){refresh()}
      if(['items','home','points'].includes(id))inspect();
    }
    function select(id){
      if(busy.value||dialog.value||id===selected.value)return;
      selected.value=id;
      info.value='';error.value='';ins.value=null;chapter.value='';item.value=null;amount.value='';
      picked.value=null;reason.value='';plan.value={};resolved.value=[];preset.value='';planName.value='';points.value={sp:0,tp:0};
      if(page.value==='kit')newPlan();
      if(!charPages.includes(page.value))page.value='home';
      inspect();
    }
    async function inspect(){
      if(!charPages.includes(page.value))return;
      const ch=target.value,n=++inspectSerial;
      detailError.value='';picked.value=null;ins.value=null;loading.value=false;
      if(!ch||!ready.value)return;
      loading.value=true;
      try{
        const data=await api('characters/'+ch.characterId+'/inspect');
        if(n!==inspectSerial)return;
        if(data.characterId!==ch.characterId||data.account!==ch.account)throw Error('角色归属变化，请刷新名单');
        ins.value=data;
        if(page.value==='points'&&data)points.value={sp:data.sp??0,tp:data.tp??0};
      }catch(e){if(n===inspectSerial)detailError.value=notice(e)}
      finally{if(n===inspectSerial)loading.value=false}
    }
    async function refresh(){
      if(busy.value||refreshing.value||dialog.value)return;
      const n=++serial,old=target.value,was=status.value;
      refreshing.value=true;error.value='';info.value='';onlineKnown.value=false;
      try{
        const s=await api('status');
        if(s.clientVersion!=='110')throw Error('请连接 110CN 专用管理后台');
        status.value=s;
        if(s.sourceIdentity!==was.sourceIdentity||s.databaseId!==was.databaseId){
          findSerial++;planSerial++;results.value=[];resolved.value=[];item.value=null;plan.value={};selected.value=null;
        }
        historyRead();defaults.value=JSON.parse(localStorage.getItem('gm110:plans:'+s.sourceIdentity)||'[]');
        const [directory,active,quests]=await Promise.allSettled([api('characters'),api('online'),api('quest-chapters')]);
        if(n!==serial)return;
        onlineKnown.value=active.value?.online===true;
        online.value=active.value?.players||[];chapters.value=quests.value?.enabled?quests.value.chapters:[];
        if(directory.status==='fulfilled'&&directory.value.status==='Ready'){
          roles.value=directory.value.characters.slice().sort((a,b)=>Number(onMap.value.has(b.characterId))-Number(onMap.value.has(a.characterId))||a.characterId-b.characterId);
          if(charPages.includes(page.value)){
            if(target.value&&target.value.account===old?.account&&target.value.name===old?.name)await inspect();
            else {selected.value=null; select(roles.value[0]?.characterId??null)}
          }
        }else{
          roles.value=[];
          if(charPages.includes(page.value))throw Error(directory.reason?.message||s.storageError||'暂时无法读取角色列表');
        }
        lastSync.value=new Date().toLocaleTimeString('zh-CN',{hour12:false});
        if(page.value==='give')lookup(0);
        if(page.value==='online'&&(!onlineKnown.value||!online.value.some(p=>p.characterId===noticeTarget.value)))noticeTarget.value=0;
        if(page.value==='fake')await loadFakePlayers();
      }catch(e){
        status.value={};roles.value=[];online.value=[];ins.value=null;records.value=[];selected.value=null;
        fail('连接失败 · '+notice(e));
      }finally{refreshing.value=false}
    }
    async function pollOnline(){
      if(onlinePolling||!ready.value||refreshing.value||document.visibilityState==='hidden')return;
      onlinePolling=true;
      try{
        const data=await api('online');
        if(!ready.value||typeof data?.online!=='boolean')return;
        onlineKnown.value=data.online;
        online.value=Array.isArray(data.players)?data.players:[];
        if(noticeTarget.value!==0&&!online.value.some(p=>p.characterId===noticeTarget.value))noticeTarget.value=0;
        lastSync.value=new Date().toLocaleTimeString('zh-CN',{hour12:false});
      }catch(e){
        // 保留上次在线状态；完整刷新会提示连接错误
      }finally{onlinePolling=false}
    }
    function onVisibilityChange(){if(document.visibilityState==='visible')pollOnline()}
    async function refreshOnline(){
      if(busy.value||refreshing.value)return;
      try{
        const data=await api('online');
        if(typeof data?.online!=='boolean')throw Error('在线接口响应异常');
        onlineKnown.value=data.online;
        online.value=Array.isArray(data.players)?data.players:[];
        if(noticeTarget.value!==0&&!online.value.some(p=>p.characterId===noticeTarget.value))noticeTarget.value=0;
        lastSync.value=new Date().toLocaleTimeString('zh-CN',{hour12:false});
        tell('在线列表已刷新');
      }catch(e){fail(e)}
    }
    function useNoticeTarget(p){
      noticeTarget.value=p.characterId;noticeText.value='';error.value='';info.value='';
      tell('已选择接收对象，请在下方输入公告内容');
    }
    async function sendNotice(){
      if(busy.value||refreshing.value||!ready.value)return;
      const text=noticeText.value.trim();
      if(!text){fail(Error('请输入公告内容'));return}
      if(noticeTarget.value!==0&&!online.value.some(p=>p.characterId===noticeTarget.value)){fail(Error('公告目标已不在线，请刷新在线列表后重新选择'));return}
      const targetLabel=noticeTarget.value===0?'全服所有在线玩家':online.value.find(p=>p.characterId===noticeTarget.value).name;
      if(!window.confirm(`确认向 ${targetLabel} 发送公告？\n\n${text}`))return;
      busy.value=true;error.value='';info.value='';
      try{
        const data=await api('notice',{text,characterId:noticeTarget.value});
        tell(`公告已发送：成功 ${data.sentCount??0} 人`+(data.failedCount?`，失败 ${data.failedCount} 人`:''));
        noticeText.value='';
        if(page.value==='audit')loadAudit(0);
      }catch(e){fail(e)}
      finally{busy.value=false}
    }
    async function kickPlayer(p){
      if(busy.value||refreshing.value||!ready.value)return;
      if(!window.confirm(`确认将 ${p.name} (#${p.characterId} / ${p.account}) 踢下线？\n仅断开当前在线连接，不会删除角色数据。`))return;
      busy.value=true;error.value='';info.value='';
      try{
        const data=await api('kick',{characterId:p.characterId,account:p.account});
        tell(data.message||'已断开在线连接');
        if(page.value==='audit')loadAudit(0);
        const onlineData=await api('online');
        if(typeof onlineData?.online==='boolean'){onlineKnown.value=onlineData.online;online.value=Array.isArray(onlineData.players)?onlineData.players:[]}
      }catch(e){fail(e)}
      finally{busy.value=false}
    }
    const hotActivities=computed(()=>activities.value.filter(a=>a.mode==='Hot'));
    const shownActivities=computed(()=>activities.value.filter(a=>activityFilter.value==='all'||(activityFilter.value==='hot'?a.mode==='Hot':a.enabled)));
    async function loadActivities(){
      if(activitiesLoading.value||!ready.value)return;
      activitiesLoading.value=true;
      try{
        const data=await api('activities');
        activities.value=Array.isArray(data.activities)?data.activities:[];
      }catch(e){activities.value=[];fail(e)}
      finally{activitiesLoading.value=false}
    }
    async function toggleActivity(a){
      if(activityBusy.value||busy.value||refreshing.value||!ready.value)return;
      const next=!a.enabled;
      if(!window.confirm(`确认${next?'启用':'停用'}活动 #${a.eventId} ${a.name}？

${a.note}`))return;
      activityBusy.value=true;error.value='';info.value='';
      try{
        const data=await api('activity',{eventId:a.eventId,enabled:next,requestId:crypto.randomUUID()});
        const now=data.activity?.enabled;
        tell(data.changed===false?`活动 #${a.eventId} ${a.name} 状态未变化`:`活动 #${a.eventId} ${a.name} 已${now?'启用':'停用'}`+(now?'：服务端已在线启用，已在线角色请重新进入城镇、切换角色或重登刷新界面。':'：服务端已在线停用，后续活动请求将被拒绝；已在线角色请重新进入城镇或重登刷新界面。'));
        activities.value=Array.isArray(data.activities)?data.activities:activities.value.map(x=>x.eventId===a.eventId?{...x,enabled:now}:x);
        if(page.value==='audit')loadAudit(0);
      }catch(e){fail(e)}
      finally{activityBusy.value=false}
    }
    async function loadFakePlayers(){
      if(fakeLoading.value||!ready.value)return;
      fakeLoading.value=true;
      try{
        const data=await api('fake-players');
        fakePlayers.value=Array.isArray(data.players)?data.players:[];
        fakeGlobalEnabled.value=data.enabled!==false;
      }catch(e){fail(e)}
      finally{fakeLoading.value=false}
    }
    async function toggleFakeGlobal(){
      if(fakeGlobalBusy.value||fakeBusy.value||!ready.value)return;
      const next=!fakeGlobalEnabled.value;
      if(!window.confirm(`确认${next?'开启':'关闭'}在线假人全局开关？

关闭后所有假人会立即从在线玩家画面中移除，并停止移动和自动聊天；配置和列表保留，重新开启后恢复显示。`))return;
      fakeGlobalBusy.value=true;error.value='';info.value='';
      try{
        const data=await api('fake-player/global',{enabled:next});
        fakeGlobalEnabled.value=data.enabled!==false;
        fakePlayers.value=Array.isArray(data.players)?data.players:fakePlayers.value;
        tell(data.enabled!==false?'在线假人全局开关已开启：假人将重新出现在公共城镇。':'在线假人全局开关已关闭：所有假人已从画面移除并停止活动。');
        if(page.value==='audit')loadAudit(0);
      }catch(e){fail(e)}
      finally{fakeGlobalBusy.value=false}
    }
    function editFake(p){
      fakeEditing.value=true;
      fakeForm.value=p?JSON.parse(JSON.stringify(p)):fakeBlank();
      fakeForm.value.equipmentTemplateIds=fakeForm.value.equipmentTemplateIds||[];
      fakeForm.value.avatarTemplateIds=fakeForm.value.avatarTemplateIds||[];
      fakeMessagesText.value=(fakeForm.value.chatMessages||[]).join('\n');
      fakeEquipText.value=fakeForm.value.equipmentTemplateIds.join(', ');
      fakeAvatarText.value=fakeForm.value.avatarTemplateIds.join(', ');
      fakeWaypointsText.value=(fakeForm.value.waypoints||[]).map(w=>`${w.x},${w.y},${w.waitMilliseconds??0},${w.gridDirection??0}`).join('\n');
      fakeSayId.value=p?p.id:0;
      error.value='';info.value='';
    }
    function newFake(){editFake(null);tell('填写假人配置后点击保存')}
    async function saveFake(){
      if(fakeBusy.value||!ready.value)return;
      const f=fakeForm.value;
      const name=String(f.name||'').trim();
      if(!name){fail(Error('请填写假人名字'));return}
      const messages=fakeMessagesText.value.split('\n').map(x=>x.trim()).filter(Boolean);
      if(messages.length>32){fail(Error('最多配置 32 条聊天语句'));return}
      const growType=typeof f.growType==='string'?parseInt(f.growType,16):Number(f.growType);
      if(!Number.isFinite(growType)){fail(Error('GrowType 格式无效，例如 0x33'));return}
      // 0x33 字符串经 parseInt(...,16) 得到十进制 51，可直接提交给服务端 byte。
      const parseIds=(text,label)=>{const arr=String(text||'').split(/[\s,，]+/).filter(Boolean).map(x=>Number(x));if(arr.some(x=>!Number.isSafeInteger(x)||x<=0||x>4294967295))throw Error(label+'模板 ID 无效');return [...new Set(arr)]};
      let eqIds,avIds;
      try{eqIds=parseIds(fakeEquipText.value,'装备');avIds=parseIds(fakeAvatarText.value,'装扮')}catch(e){fail(e);return}
      const waypoints=String(fakeWaypointsText.value||'').split(/\n/).map(x=>x.trim()).filter(Boolean).map((line,i)=>{const parts=line.split(/[\s,，]+/).filter(Boolean);if(parts.length<2)throw Error(`路点第 ${i+1} 行格式应为 X,Y[,等待毫秒[,方向]]`);const [x,y,w,g]=parts.map(Number);if(![x,y,w??0,g??0].every(Number.isFinite)||x<=0||y<=0||x>32767||y>32767||(w??0)<0||(w??0)>3600000||(g??0)<0||(g??0)>9)throw Error(`路点第 ${i+1} 行数值超出范围`);return {x:Math.round(x),y:Math.round(y),waitMilliseconds:Math.round(w??0),gridDirection:Math.round(g??0)}});
      if(f.kind==='Stroll'&&!waypoints.length){fail(Error('巡街假人至少需要一个路点，例如 600,240,2000,0'));return}
      const payload={...f,name,chatMessages:messages,id:Number(f.id)||0,job:Number(f.job),level:Number(f.level),growType,channelId:Number(f.channelId),town:Number(f.town),area:Number(f.area),x:Number(f.x),y:Number(f.y),direction:Number(f.direction),moveRadius:Number(f.moveRadius),moveSpeed:Number(f.moveSpeed),moveIntervalMs:Number(f.moveIntervalMs),chatIntervalMs:Number(f.chatIntervalMs),enabled:!!f.enabled,moveEnabled:!!f.moveEnabled,chatEnabled:!!f.chatEnabled,equipmentTemplateIds:eqIds,avatarTemplateIds:avIds,kind:f.kind||'Stand',waypoints,pixelsPerSecond:Number(f.pixelsPerSecond)||120,speed:Number(f.speed)||100,machineLevel:Number(f.machineLevel)||1,fee:Number(f.fee)||0};
      fakeBusy.value=true;error.value='';info.value='';
      try{
        const data=await api('fake-player',payload);
        fakePlayers.value=data.players||[];
        if(data.enabled!=null)fakeGlobalEnabled.value=data.enabled!==false;
        const saved=(data.players||[]).find(x=>x.name===name);
        tell(saved?`已保存假人 #${saved.id} ${saved.name}`:'已保存假人配置');
        if(saved){fakeForm.value=JSON.parse(JSON.stringify(saved));fakeEditing.value=true;fakeSayId.value=saved.id}
        if(page.value==='audit')loadAudit(0);
      }catch(e){fail(e)}
      finally{fakeBusy.value=false}
    }
    async function deleteFake(p){
      if(fakeBusy.value||!ready.value)return;
      if(!window.confirm(`确认删除假人 ${p.name}（#${p.id}）？`))return;
      fakeBusy.value=true;error.value='';info.value='';
      try{
        const data=await api('fake-player/delete',{characterId:p.id});
        fakePlayers.value=data.players||[];
        tell('已删除假人 '+p.name);
        if(fakeSayId.value===p.id){fakeSayId.value=0;fakeEditing.value=false;fakeForm.value=fakeBlank();fakeMessagesText.value='';fakeWaypointsText.value='';fakeEquipText.value='';fakeAvatarText.value=''}
        if(page.value==='audit')loadAudit(0);
      }catch(e){fail(e)}
      finally{fakeBusy.value=false}
    }
    async function sayFake(){
      if(fakeBusy.value||!ready.value)return;
      if(!fakeGlobalEnabled.value){fail(Error('在线假人全局开关已关闭，无法发言'));return}
      const id=Number(fakeSayId.value)||0;
      const text=(fakeSayText.value||'').trim();
      if(!id||!text){fail(Error('请选择假人并输入要说的话'));return}
      fakeBusy.value=true;error.value='';info.value='';
      try{
        const data=await api('fake-player/say',{characterId:id,text});
        tell(`假人已说话：送达 ${data.sentCount??0} 名同场景在线玩家`);
        fakeSayText.value='';
        if(page.value==='audit')loadAudit(0);
      }catch(e){fail(e)}
      finally{fakeBusy.value=false}
    }
    async function loadAudit(start=0){
      if(auditLoading.value||!ready.value)return;
      auditLoading.value=true;
      try{
        const query=new URLSearchParams({account:auditFilters.value.account.trim(),action:auditFilters.value.action.trim(),q:auditFilters.value.q.trim(),offset:Math.max(0,start),limit:auditLimit});
        const data=await api('audit?'+query);
        audit.value={total:data.total||0,entries:Array.isArray(data.entries)?data.entries:[]};
        auditOffset.value=Math.max(0,start);
      }catch(e){audit.value={total:0,entries:[]};fail(e)}
      finally{auditLoading.value=false}
    }
    const auditCsvUrl=computed(()=>'/api/s9a1/audit/csv?'+new URLSearchParams({account:auditFilters.value.account.trim(),action:auditFilters.value.action.trim(),q:auditFilters.value.q.trim()}).toString());
    async function lookup(start=0){
      const n=++findSerial;
      looking.value=true;error.value='';offset.value=start;
      const query=new URLSearchParams({q:term.value.trim(),kind:category.value,tag:tag.value,rarity:rarity.value,minLevel:minimum.value||0,
        offset:start,limit:24,sort:category.value==='equipment'?'-level':'name',real:1});
      try{const data=await api('items?'+query);if(n===findSerial){results.value=data.items;total.value=data.total}}
      catch(e){if(n===findSerial){results.value=[];total.value=0;fail(e)}}finally{if(n===findSerial)looking.value=false}
    }
    function choose(row){item.value=row;count.value=1;craft.value=defaultCraft();error.value=''}
    function chooseType(kind){category.value=kind;tag.value='';lookup(0)}
    function useForKit(row){
      if(!plan.value.weapon)newPlan();
      plan.value[row.tag]={...craft.value,id:row.itemId};
      go('kit');resolveKit();
    }
    function newPlan(){
      preset.value='';planName.value='';
      kitStats.value={qualityPercent:100,reinforcement:15,forge:8,amplificationType:4,amplificationValue:1};
      plan.value=Object.fromEntries(slots.map((k,i)=>[k,{id:i?presetIds[i]:weapons[target.value?.job]||presetIds[0],...kitStats.value}]));
      resolveKit();
    }
    function applyStats(){for(const k of slots)Object.assign(plan.value[k],kitStats.value);tell('已套用至全部位，锻造仅用于武器')}
    function savePlan(){
      try{
        const name=planName.value.trim();
        if(!name||name.length>32)throw Error('请填写 1–32 字的方案名');
        loadout(status.value,{...target.value,level:110},plan.value,resolved.value);
        const next=defaults.value.filter(p=>p.name!==name);
        if(next.length>=30)throw Error('本机最多保存 30 套方案');
        const copy=JSON.parse(JSON.stringify({name,rows:plan.value}));
        next.push(copy);localStorage.setItem('gm110:plans:'+status.value.sourceIdentity,JSON.stringify(next));
        defaults.value=next;preset.value=name;tell('方案已保存在本机');
      }catch(e){fail(e)}
    }
    function loadPlan(){
      const saved=defaults.value.find(x=>x.name===preset.value);
      if(!saved){newPlan();return}
      planName.value=saved.name;plan.value=JSON.parse(JSON.stringify(saved.rows));resolveKit();
    }
    const resolveOne=k=>resolved.value.find(x=>x.itemId===plan.value[k]?.id&&x.tag===k);
    async function resolveKit(){
      const n=++planSerial;resolved.value=[];error.value='';
      try{
        const ids=slots.map(k=>int(plan.value[k].id,3,4294967295,tags[k]+'编号'));
        const data=await api('items/resolve',{ids});if(n!==planSerial)return;
        resolved.value=data.items;
        if(slots.some(k=>!resolveOne(k)))throw Error('请核对标红的装备编号和部位');
      }catch(e){if(n===planSerial)fail(e)}
    }
    const owned=computed(()=>{
      const d=ins.value;if(!d)return [];
      const rows=container.value==='已穿戴'?d.worn:container.value==='仓库'?d.cargoItems:container.value==='背包'?d.bagItems:
        (d.specialItems||[]).filter(x=>container.value==='装扮'?x.kind==='Avatar':x.kind!=='Avatar');
      return (rows||[]).filter(x=>(x.name+' '+x.templateId).toLowerCase().includes(filter.value.trim().toLowerCase()));
    });
    const actions=computed(()=>{
      const x=picked.value;if(!x||x.locked||container.value==='已穿戴'||(onlineKnown.value?onMap.value.has(selected.value):ins.value?.online)||!ins.value?.revision)return [];
      const out=[];
      if(x.kind==='Avatar'?x.location!==1:['Pet','PetArtifact'].includes(x.kind)?x.location!==7:![0,2,7,12,49].includes(x.location))return [];
      if(x.kind==='Stackable')out.push(['Count','调整数量']);
      if(['Weapon','Equipment'].includes(x.kind))out.push(['Craft','修改打造']);
      if(x.kind==='Pet')out.push(['Satiety','调整饱食度']);
      if(out.length||x.firstSlot!=null&&x.lastSlot!=null)out.push(['Move','移动至空格']);
      return out;
    });
    function pick(x){
      picked.value=x;reason.value='';
      change.value={action:actions.value[0]?.[0]||'',count:x.count,reinforcement:x.reinforcement,forge:x.forge,
        amplificationType:x.amplificationType,amplificationValue:x.amplificationValue||1,satiety:x.satiety,destinationSlot:''};
    }
    function itemChange(ch){
      const x=picked.value,d=ins.value,c=change.value;
      if(!x||!d||!actions.value.some(a=>a[0]===c.action)||!reason.value.trim())throw Error('请选择可编辑的物品并填写变更原因');
      const edit={action:c.action,instanceId:x.instanceId.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/,'$1-$2-$3-$4-$5'),
        templateId:x.templateId,location:x.location,slot:x.slot,revision:String(d.revision),accountRevision:String(d.accountRevision)};
      let summary='';
      if(c.action==='Count'){edit.count=int(c.count,1,x.stackLimit,'数量');summary='数量 '+x.count+' → '+edit.count}
      if(c.action==='Move'){
        edit.destinationSlot=int(c.destinationSlot,x.firstSlot??0,x.lastSlot??65535,'格位');
        if(edit.destinationSlot===x.slot)throw Error('请选择其他空格位');
        summary='格位 '+x.slot+' → '+edit.destinationSlot;
      }
      if(c.action==='Satiety'){edit.satiety=int(c.satiety,0,100,'饱食度');summary='饱食度 '+x.satiety+' → '+edit.satiety}
      if(c.action==='Craft'){
        edit.reinforcement=int(c.reinforcement,0,31,'强化或增幅等级');edit.forge=x.kind==='Weapon'?int(c.forge,0,8,'锻造'):0;
        edit.amplificationType=int(c.amplificationType,0,4,'增幅属性');
        edit.amplificationValue=edit.amplificationType?int(c.amplificationValue,1,65535,'红字数值'):0;
        summary=craftText(edit);
      }
      return request(status.value,ch,'maintenance',{kind:'EditItem',reason:reason.value.trim(),itemEdit:edit},x.name+' #'+x.templateId+' · '+summary);
    }

    const quest=computed(()=>chapters.value.find(c=>c.key===chapter.value));
    function preview(){
      error.value='';info.value='';
      try{
        const ch=target.value,s=status.value;
        if(!ch||!ready.value||refreshing.value)throw Error('请刷新后选择目标角色');
        let rows=[];
        switch(page.value){
          case 'give':{
            const x=item.value,total=int(count.value,1,x.kind==='equipment'?100:100000000,'发放总数量');
            const parts=splitGrantMails(x,total);
            rows=parts.map(p=>{
              const b=itemGrant(x,p.count,craft.value);
              const multi=parts.length>1?` · 第 ${p.index}/${p.total} 封（每封 ${fmt(p.count)} 件）`:'';
              return request(s,ch,'grant',{...b,sender:sender.value.trim(),title:mailTitle.value.trim()},
                x.name+' #'+x.itemId+' × '+total+multi+(x.kind==='equipment'?' · '+craftText(b):''));
            });
            break;
          }
          case 'money':{
            const credit=currency.value==='credit';
            rows.push(request(s,ch,credit?'credit':'grant',credit?{amount:amount.value}:{templateId:0,count:0,gold:amount.value},
              (credit?'账号点券 +':'角色邮件金币 +')+fmt(amount.value)));break;
          }
          case 'kit':rows=loadout(s,ch,plan.value,resolved.value);break;
          case 'items':rows.push(itemChange(ch));break;
          case 'points':{
            if(!ins.value||ins.value.characterId!==ch.characterId)throw Error('请先等待角色数据读取完成');
            const sp=int(points.value.sp,0,65535,'SP'),tp=int(points.value.tp,0,65535,'TP');
            if(sp===ins.value.sp&&tp===ins.value.tp)throw Error('SP 和 TP 均未修改');
            rows.push(request(s,ch,'maintenance',{kind:'SetSkillPoints',sp,tp},
              'SP '+ins.value.sp+' → '+sp+'，TP '+ins.value.tp+' → '+tp));break;
          }
          case 'quest':rows.push(request(s,ch,'quest-chapter',{chapterKey:chapter.value},quest.value?.label+' · '+quest.value?.summary));break;
          case 'ops':{
            if(!ins.value||ins.value.characterId!==ch.characterId)throw Error('请先等待角色数据读取完成');
            const why=reason.value.trim();
            if(opsKind.value==='RestoreFatigue'){
              rows.push(request(s,ch,'maintenance',{kind:'RestoreFatigue',reason:why},'恢复疲劳 '+fmt(ins.value.fatigue)+' → '+fmt(ins.value.fatigueLimit)+(why?' · '+why:'')));
            }else if(opsKind.value==='SetContract'){
              const days=int(contractDays.value,0,3650,'契约天数'),type=int(contractType.value,1,255,'契约类型');
              rows.push(request(s,ch,'maintenance',{kind:'SetContract',contractType:type,contractDays:days,reason:why},contractTypes[type]+' · '+(days?days+' 天':'清空')+(why?' · '+why:'')));
            }else if(opsKind.value==='DeleteMails'){
              const ids=mailIdList(mailIds.value);
              rows.push(request(s,ch,'maintenance',{kind:'DeleteMails',mailIds:ids,forceDelete:!!forceDelete.value,reason:why},'清理 '+ids.length+' 封邮件'+(forceDelete.value?'（强制删除，未领附件将丢弃）':'（仅安全删除）')+(why?' · '+why:'')));
            }else if(opsKind.value==='WalletDelta'){
              const ceraDelta=wallet.value.ceraDelta||0,goldDelta=wallet.value.goldDelta||0,coinDelta=wallet.value.coinDelta||0;
              rows.push(request(s,ch,'maintenance',{kind:'WalletDelta',ceraDelta,goldDelta,coinDelta,reason:why},`点券 ${ceraDelta>=0?'+':''}${fmt(ceraDelta)}，金币 ${goldDelta>=0?'+':''}${fmt(goldDelta)}，复活币 ${coinDelta>=0?'+':''}${fmt(coinDelta)}`+(why?' · '+why:'')));
            }else throw Error('未知的维护操作');
            break;
          }
          default:return;
        }
        confirm.value=false;dialog.value={rows};
      }catch(e){fail(e)}
    }
    function resume(row){
      try{
        const rows=records.value.filter(r=>pending(r)&&r.account===row.account&&r.body.characterId===row.body.characterId);
        rows.forEach(r=>verifyTarget(r,status.value,target.value));
        confirm.value=false;dialog.value={rows,retry:true};error.value='';info.value='';
      }catch(e){fail(e)}
    }
    async function submit(){
      if(busy.value||!confirm.value||!dialog.value)return;
      const {rows,retry}=dialog.value;
      busy.value=true;dialog.value=null;confirm.value=false;error.value='';info.value='';
      try{
        await navigator.locks.request('gm110-operator',async()=>{
          const s=await api('status'),directory=await api('characters');
          const ch=directory.characters.find(c=>c.characterId===selected.value);
          if(directory.status!=='Ready'||!ch||ch.level!==target.value?.level)throw Error('角色状态已变化，请刷新');
          rows.forEach(r=>verifyTarget(r,s,ch));
          if(s.token!==status.value.token)throw Error('管理后台已重启，请刷新');
          if(!retry)journal(localStorage,rows);
          let okCount=0;
          for(const r of rows){
            const saved=journal(localStorage).find(x=>x.body.requestId===r.body.requestId);
            if(!saved||saved.status!==r.status)throw Error('操作记录已变化，请刷新核对');
            journal(localStorage,[],{...r,status:r.status==='queued'?'queued':'unknown'});
            tell('正在提交 '+(okCount+1)+' / '+rows.length);
            const [ok,v]=await api(r.kind,r.body,true);
            const result=classify(r,ok,v);
            const detail=result==='confirmed'?(v.messageId?'邮件 #'+v.messageId:v.currentCera!=null?'余额 '+fmt(v.currentCera):
              v.clearedQuests!=null?'清理前置 '+v.clearedQuests+' 条':v.result?.summary||'已回读'):v.error||labels[result];
            journal(localStorage,[],{...r,status:result,detail});
            if(result!=='confirmed')throw Error(labels[result]+' · '+detail+'。请查看操作记录');
            okCount++;
            tell('已确认 '+okCount+' / '+rows.length+' · '+detail);
          }
          if(page.value==='money')amount.value='';
          if(page.value==='give')item.value=null;
          if(page.value==='ops'){mailIds.value='';wallet.value={ceraDelta:0,goldDelta:0,coinDelta:0};reason.value=''}
        });
      }catch(e){info.value='';fail(notice(e)+' · 如有待核对请求，请沿用原编号处理')}
      finally{busy.value=false;historyRead();await inspect()}
    }
    function archive(row){
      if(!window.confirm('已对照服务端记录和角色实际资产核实结果？此操作只结束本机跟踪，不会撤销已提交的变更。未核实就重新发放可能导致重复。'))return;
      navigator.locks.request('gm110-operator',()=>{
        try{
          const actual=journal(localStorage).find(x=>x.body.requestId===row.body.requestId);
          if(actual?.status!==row.status)throw Error('操作记录已更新，请重新核对');
          journal(localStorage,[],{...row,status:'archived',detail:'人工结束跟踪 · '+(row.detail||labels[row.status])});
        }catch(e){fail(e)}finally{historyRead()}
      });
    }
    function switchTab(t){container.value=t;picked.value=null;filter.value=''}
    onMounted(()=>{
      window.addEventListener('storage',e=>{if(e.key===GM110.storageKey)historyRead()});
      document.addEventListener('visibilitychange',onVisibilityChange);
      refresh();
      onlineTimer=setInterval(pollOnline,5000);
    });
    onUnmounted(()=>{
      if(onlineTimer){clearInterval(onlineTimer);onlineTimer=null}
      document.removeEventListener('visibilitychange',onVisibilityChange);
    });
    return {pages,page,heading,go,status,refresh,refreshing,busy,ready,error,detailError,info,lastSync,roles,onlineKnown,online,onMap,currentOnline,
      search,onlyOnline,visible,selected,select,target,loading,ins,inspect,fmt,time,job,locNames,colors,tags,amp,slots,category,term,tag,rarity,minimum,results,total,
      offset,looking,lookup,chooseType,choose,item,craft,count,sender,mailTitle,giveSplit,useForKit,currency,amount,plan,kitStats,preset,defaults,planName,
      savePlan,loadPlan,newPlan,applyStats,resolveKit,resolveOne,editorTabs,container,switchTab,filter,owned,picked,pick,actions,change,reason,
      chapters,chapter,quest,records,pendingNum,labels,pending,resume,archive,preview,dialog,confirm,submit,titles:GM110.title,craftText,points,
      noticeTarget,noticeText,refreshOnline,useNoticeTarget,sendNotice,kickPlayer,
      activities,activitiesLoading,activityFilter,activityBusy,hotActivities,shownActivities,loadActivities,toggleActivity,
      opsKind,contractType,contractDays,mailIds,forceDelete,wallet,contractTypes,
      audit,auditOffset,auditLimit,auditLoading,auditFilters,auditLabels,loadAudit,auditCsvUrl,
      charPages,needsCharacter,fakePlayers,fakeLoading,fakeBusy,fakeEditing,fakeGlobalEnabled,fakeGlobalBusy,toggleFakeGlobal,fakeForm,fakeMessagesText,fakeSayId,fakeSayText,fakeChannels,fakeJobs,fakeKinds,fakeEquipText,fakeAvatarText,fakeWaypointsText,fakeEquipPresets,fakeAvatarPresets,loadFakePlayers,editFake,newFake,saveFake,deleteFake,sayFake};
  }
}).mount('#app');
