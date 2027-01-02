#!/usr/bin/env node
// Run from web: node scripts/capture-docs.mjs. Starts an isolated Vite server; every API response
// and media image is fabricated locally. External requests and unexpected API paths are rejected.
import { chromium, expect } from '@playwright/test'
import { spawn, execFileSync } from 'node:child_process'
import { createHash } from 'node:crypto'
import { readFile, mkdir, writeFile, copyFile } from 'node:fs/promises'
import { resolve, dirname } from 'node:path'
import { fileURLToPath } from 'node:url'
import * as f from './docs-fixtures.mjs'
const web = resolve(dirname(fileURLToPath(import.meta.url)), '..')
const output = resolve(web, '../docs/images')
const port = Number(process.env.DOCS_PORT ?? 4197)
// The documentation shows the dark appearance. --scheme=light or --scheme=both captures the other
// as well, for when a page needs it.
const schemeArgument = process.argv.find(arg => arg.startsWith('--scheme='))?.slice('--scheme='.length) ?? 'dark'
const schemes = schemeArgument === 'both' ? ['dark', 'light'] : [schemeArgument]
if (!schemes.every(scheme => scheme === 'dark' || scheme === 'light')) throw Error(`Unknown --scheme=${schemeArgument}; use dark, light or both.`)
const origin = `http://127.0.0.1:${port}`
const server = spawn(process.execPath, ['node_modules/vite/bin/vite.js','--host','127.0.0.1','--port',String(port),'--strictPort'], {cwd:web,stdio:'pipe'})
let serverError='';server.stderr.on('data',d=>serverError+=d)
// HTTP alone cannot identify our build: an unrelated process may already own the port.
// Require this child to announce its own ready URL before accepting an HTTP response.
const serverReady = new Promise((ready, reject) => {
 let stdout = ''
 const timeout = setTimeout(() => reject(Error('Vite did not become ready within 15 seconds.')), 15_000)
 server.once('error', error => { clearTimeout(timeout); reject(error) })
 server.once('exit', code => { clearTimeout(timeout); reject(Error(`Vite exited before capture (${code}): ${serverError}`)) })
 server.stdout.on('data', data => {
  stdout += String(data).replace(/\x1b\[[0-9;]*m/g, '')
  if (stdout.includes(`${origin}/`)) { clearTimeout(timeout); ready() }
 })
})
const json=(route,body)=>route.fulfill({contentType:'application/json',body:JSON.stringify(body)})
const unexpected=new Set(), captured=[]
let browser
try {
 await serverReady
 if(server.exitCode!==null) throw Error(serverError)
 if(!(await fetch(origin,{signal:AbortSignal.timeout(5000)})).ok) throw Error('The owned Vite server did not answer successfully.')
 if(process.argv.includes('--check-server')) console.log('Owned Vite server is ready; startup check passed.')
 else {
 await mkdir(output,{recursive:true})
 browser=await chromium.launch()
 // Generate a playable, entirely synthetic landscape clip in Chromium. No FFmpeg or external
 // media download is needed, so the same capture command works on every Playwright host.
 const mediaPage=await browser.newPage()
 const clip=Buffer.from(await mediaPage.evaluate(async()=>{
  const canvas=document.createElement('canvas');canvas.width=960;canvas.height=540
  const ctx=canvas.getContext('2d'),chunks=[]
  const recorder=new MediaRecorder(canvas.captureStream(24),{mimeType:'video/webm;codecs=vp8',videoBitsPerSecond:2_000_000})
  const result=new Promise(resolve=>{recorder.ondataavailable=e=>chunks.push(e.data);recorder.onstop=async()=>{const bytes=new Uint8Array(await new Blob(chunks).arrayBuffer());let binary='';for(const byte of bytes)binary+=String.fromCharCode(byte);resolve(btoa(binary))}})
  function draw(){const sky=ctx.createLinearGradient(0,0,0,540);sky.addColorStop(0,'#2b6583');sky.addColorStop(1,'#c2b890');ctx.fillStyle=sky;ctx.fillRect(0,0,960,540);ctx.fillStyle='#e6daba';ctx.beginPath();ctx.arc(700,150,65,0,Math.PI*2);ctx.fill();for(let layer=0;layer<3;layer++){ctx.fillStyle=['#426779','#284d61','#163345'][layer];ctx.beginPath();ctx.moveTo(0,290+layer*70);for(let x=0;x<=960;x+=80)ctx.lineTo(x,270+layer*70+Math.sin(x/110+layer)*65);ctx.lineTo(960,540);ctx.lineTo(0,540);ctx.fill()}ctx.font='18px sans-serif';ctx.fillStyle='#dce8df';ctx.fillText('LUMEN COAST · FABRICATED DOCUMENTATION MEDIA',30,508)}
  draw();recorder.start();const timer=setInterval(draw,40);await new Promise(r=>setTimeout(r,12000));clearInterval(timer);recorder.stop();return await result
 }),'base64');await mediaPage.close()
 for(const scheme of schemes){
 let calibrationKind='Video',calibrationLibrary=1
 let queueStatus=f.queue,watcher={...f.watcher},specialJob=null
 const sessionId='11111111-1111-1111-1111-111111111111'
 function comparison(){return {id:sessionId,libraryId:calibrationLibrary,mediaFileId:1,source:calibrationKind==='Image'?'Lumen landscape.png':f.files[0].relativePath,mediaKind:calibrationKind,status:'Comparing',preparationProgress:1,preparationState:'Working',error:null,result:null,variants:['ORIGINAL','A','B','C','D',...(calibrationKind==='Image'?['E']:[])].map((name,index)=>({name,isOriginal:index===0,diagnostics:null,samples:Array.from({length:calibrationKind==='Image'?1:3},(_,scene)=>({sampleNumber:scene+1,sampleCount:calibrationKind==='Image'?1:3,durationSeconds:calibrationKind==='Image'?0:12,url:`/api/calibration/${sessionId}/variants/${name}/samples/${scene}/content`,startSeconds:0,gainDb:0}))}))}}
 const context=await browser.newContext({viewport:{width:1440,height:1000},deviceScaleFactor:1,colorScheme:scheme,reducedMotion:'reduce',locale:'en-GB',timezoneId:'UTC'})
 await context.addInitScript(scheme=>{localStorage.setItem('optimisarr.theme',scheme);localStorage.setItem('optimisarr:locale','en')},scheme)
 await context.route('**/*',async route=> {
  const url=new URL(route.request().url()),path=url.pathname
  if(url.origin!==origin) throw Error(`External request blocked: ${url.origin}`)
  if(path==='/hubs/jobs/negotiate') return json(route,{negotiateVersion:1,connectionId:'documentation',connectionToken:'documentation',availableTransports:[{transport:'WebSockets',transferFormats:['Text']}]})
  if(!path.startsWith('/api/'))return route.continue()
  if(path.endsWith('/thumbnail'))return route.fulfill({contentType:'image/svg+xml',body:f.artwork(path.split('/')[3])})
  if(/^\/api\/media\/\d+\/frames\/\d+$/.test(path))return route.fulfill({contentType:'image/svg+xml',body:f.artwork(path.split('/')[3],true)})
  if(path.endsWith('/artwork'))return route.fulfill({contentType:'image/svg+xml',body:f.artwork(path.split('/')[3])})
  if(path==='/api/auth/status')return json(route,{required:false})
  if(path==='/api/setup')return json(route,{version:1,completedStep:5,currentStep:5,stepCount:5,completed:true})
  if(path==='/api/health')return json(route,{status:'healthy',service:'optimisarr',version:f.applicationVersion})
  if(path==='/api/settings')return json(route,f.settings)
  if(path==='/api/settings/logging')return json(route,f.loggingSettings)
  if(/^\/api\/(jobs\/\d+\/log|logs\/server|workers\/\d+\/log)\/entries$/.test(path))return json(route,f.jobLog)
  if(path==='/api/settings/appearance')return json(route,{brandStyle:'pulse',colourScheme:'pulse'})
  if(path==='/api/results')return json(route,f.results)
  if(path==='/api/results/daily')return json(route,f.dailyResults)
  if(path==='/api/settings/cleanup')return json(route,{retentionDays:14,dryRunMode:true,failedOutputCount:1,failedOutputBytes:2e9,quarantinedOriginalCount:0,quarantinedOriginalBytes:0,planToken:'documentation',totalCount:1,totalBytes:2e9})
  if(path==='/api/system/tools')return json(route,{tools:f.tools})
  if(path==='/api/system/hardware')return json(route,{hardware:f.hardware})
  if(path==='/api/stats')return json(route,{...f.stats,running:queueStatus.runningJobs,queued:queueStatus.canStart?f.stats.queued:3})
  if(path==='/api/jobs') {
   const jobs=queueStatus.canStart?f.jobs:f.jobs.map(job=>job.status==='Transcoding'?{...job,status:'Queued',progress:null,startedAt:null}:job)
   return json(route,url.searchParams.get('live')==='true'?jobs.filter(job=>['Probing','Transcoding','Verifying','Leased','AwaitingVerification'].includes(job.status)):jobs)
  }
  if(/^\/api\/jobs\/\d+$/.test(path)) {
   const id=Number(path.split('/').pop())
   const match=(specialJob&&specialJob.id===id?specialJob:null)??f.jobs.find(job=>job.id===id)
   return match?json(route,match):route.fulfill({status:404,contentType:'application/json',body:'{}'})
  }
  if(path==='/api/jobs/failures')return json(route,[{category:'Verification',description:'The output did not meet a required verification gate.',count:1,samples:[{jobId:6,mediaFileId:6,relativePath:f.files[5].relativePath,jobType:'Normal',errorMessage:f.jobs[5].errorMessage,verificationChecks:[]}]}])
  if(path==='/api/queue/status')return json(route,queueStatus)
  if(path==='/api/libraries')return json(route,f.libraries)
  if(path==='/api/libraries/1/duplicates')return json(route,f.duplicateReport)
  if(path==='/api/library-options')return json(route,f.options)
  if(/^\/api\/libraries\/\d+\/access$/.test(path)) {const library=f.libraries[Number(path.split('/')[3])-1];return json(route,{path:library.path,exists:true,readable:true,writable:true,ok:true,message:'Ready',issue:'none',fileSystemId:'documentation',mountId:'1',mountPoint:'/data',fileSystemType:'ext4',availableBytes:680e9,totalBytes:2e12,atomicWithWork:true,atomicWithQuarantine:true})}
  if(path==='/api/candidates/summary')return json(route,f.libraries.map(l=>({libraryId:l.id,eligible:l.id===1?7:12,skipped:l.fileCount-(l.id===1?7:12)})))
  if(path==='/api/candidates')return json(route,f.candidates)
  if(path==='/api/exclusions')return json(route,[{id:1,mediaFileId:6,libraryId:1,path:'/data/films/'+f.files[5].relativePath,relativePath:f.files[5].relativePath,source:'RepeatedFailures',reason:'Quality target not met after the recovery retry. Original retained.',createdAt:f.when}])
  if(/^\/api\/media\/\d+\/plan$/.test(path))return json(route,f.plan)
  if(path==='/api/settings/dry-run-unlock')return json(route,f.unlockEffects)
  const oneFile=path.match(/^\/api\/inventory\/(\d+)$/);if(oneFile){const file=f.files[Number(oneFile[1])-1];return json(route,{file,eligible:file.id!==3,reason:file.id===3?'Already uses the target codec.':'Video qualifies for the library’s HEVC target.'})}
  if(path==='/api/inventory')return json(route,{items:f.files.map(file=>({file,eligible:file.id!==3,reason:file.id===3?'Already uses the target codec.':'Video qualifies for the library’s HEVC target.'})),total:f.files.length,counts:{all:f.files.length,eligible:7,skipped:1,unprobed:0,interlaced:0}})
  if(path==='/api/replacements')return json(route,f.replacements)
  if(path==='/api/quarantine/duplicates')return json(route,[])
  if(path==='/api/libraries/1/duplicates/cleanup/preview')return json(route,{ready:true,groups:1,copies:1,bytesToFree:1024,leftAlone:{}})
  if(path==='/api/libraries/1/duplicates/cleanup')return json(route,{libraryId:1,running:false,total:0,done:0,moved:0,bytesHeld:0,failures:[]})
  if(path==='/api/libraries/1/duplicates/schedule')return json(route,{libraryId:1,enabled:false,supported:true,dryRun:false,lastRunAt:null,lastOutcome:null,lastMoved:0,lastBytes:0,nextRunAfter:null})
  if(/^\/api\/replacements\/\d+$/.test(path))return json(route,f.replacements[Number(path.split('/').pop())-1])
  if(path.endsWith('/content')||path.includes('/stream'))return calibrationKind==='Image'&&path.includes('/calibration/')?route.fulfill({contentType:'image/svg+xml',body:f.artwork(1,true)}):route.fulfill({status:200,contentType:'video/webm',body:clip})
  if(path==='/api/workers')return json(route,f.workers)
  if(path==='/api/workers/pairing-code')return route.fulfill({status:204})
  if(path==='/api/activity-watchers')return json(route,[watcher])
  if(path==='/api/activity-watchers/1'&&route.request().method()==='PUT') {
   watcher={...watcher,...route.request().postDataJSON()}
   queueStatus={...f.playbackQueue,playbackHolds:f.playbackQueue.playbackHolds.map(hold=>({...hold,user:watcher.showViewerNames?hold.user:null,device:watcher.showViewerNames?hold.device:null}))}
   return json(route,watcher)
  }
  if(path==='/api/arr-connections')return json(route,[{id:1,name:'Film imports',type:'Radarr',baseUrl:'https://films.example.com',hasApiKey:true,enabled:true,createdAt:f.when,updatedAt:f.when}])
  if(path==='/api/notification-targets')return json(route,[{id:1,name:'Media updates',type:'Webhook',url:'https://notifications.example.com/optimisarr',hasToken:false,enabled:true,notifyOnReplacement:true,notifyOnFailure:true,createdAt:f.when,updatedAt:f.when}])
  if(path.endsWith('/calibration/sources')) {calibrationLibrary=Number(path.split('/')[3]);calibrationKind=calibrationLibrary===4?'Image':'Video';return json(route,[{mediaFileId:1,relativePath:calibrationKind==='Image'?'Lumen landscape.png':f.files[0].relativePath,durationSeconds:calibrationKind==='Image'?0:4200,width:1920,height:1080,mediaKind:calibrationKind,isHdr:false}])}
  if(path.endsWith('/calibration')&&route.request().method()==='POST')return json(route,comparison())
  if(path===`/api/calibration/${sessionId}`)return route.request().method()==='DELETE'?route.fulfill({status:204}):json(route,comparison())
  unexpected.add(path);return route.fulfill({status:404,contentType:'application/json',body:'{}'})
 })
 await context.routeWebSocket('**/hubs/jobs?*',socket=>{let timer;socket.onClose(()=>clearInterval(timer));socket.onMessage(message=>{if(String(message).includes('"protocol"')){socket.send('{}\u001e');const sendProgress=()=>{if(queueStatus.runningJobs>0)socket.send(JSON.stringify({type:1,target:'jobProgress',arguments:[{jobId:1,progress:.68,fps:124,speed:4.2,etaSeconds:320}]})+'\u001e')};for(let i=0;i<60;i++)socket.send(JSON.stringify({type:1,target:'systemMetrics',arguments:[{cpuPercent:34+Math.sin(i/6)*8,gpuSupported:true,gpuPercent:68+Math.sin(i/8)*11,gpuEngine:'Intel video engine'}]})+'\u001e');sendProgress();clearInterval(timer);timer=setInterval(sendProgress,200)}})})
 const page=await context.newPage(),errors=[]
 await page.clock.setFixedTime(new Date('2026-09-17T12:00:30Z'))
 page.on('pageerror',error=>errors.push(error.message))
 // A page's code arrives after its route, so wait for the page itself, not its placeholder.
 async function go(route) {await page.goto(`${origin}/#${route}`);await page.locator('main').waitFor();await expect(page.locator('main .page-pending')).toHaveCount(0,{timeout:15_000});await page.waitForTimeout(500);await page.evaluate(()=>document.fonts.ready)}
 async function shot(name,selector='main') {
  await page.mouse.move(0,0);await page.waitForTimeout(100)
  const target=selector?page.locator(selector):page
  await target.screenshot({path:resolve(output,`optimisarr-${name}-${scheme}.png`),animations:'disabled'})
  captured.push(`optimisarr-${name}-${scheme}.png`);console.log(`Captured ${name} (${scheme})`)
 }
 async function aliases(source,names){for(const name of names){await copyFile(resolve(output,`optimisarr-${source}-${scheme}.png`),resolve(output,`optimisarr-${name}-${scheme}.png`));captured.push(`optimisarr-${name}-${scheme}.png`)}}
 await go('/');await expect(page.getByRole('heading',{name:'Dashboard',exact:true})).toBeVisible();const dashHeight=await page.locator('main').evaluate(main=>main.scrollHeight+window.innerHeight-main.clientHeight);await page.setViewportSize({width:1440,height:Math.max(dashHeight,1000)});await page.waitForTimeout(200);await shot('dashboard',null);await shot('dashboard-main');await aliases('dashboard-main',['dashboard-savings'])
 const activePanel='section[aria-labelledby="in-flight-heading"]'
 await shot('progress',activePanel)
 await page.setViewportSize({width:1440,height:1000})
 await go('/settings/system')
 const contrast=page.getByRole('checkbox',{name:'Colour-blind mode'})
 await contrast.check()
 await shot('settings-appearance','#appearance')
 await go('/')
 await expect(page.locator('html')).toHaveClass(/enhanced/)
 await shot('progress-colour-blind',activePanel)
 await go('/settings/system')
 await contrast.uncheck()
 await go('/libraries');await expect(page.locator('[data-library-card="1"]')).toBeVisible();await shot('libraries',null);await shot('libraries-main')
 await page.setViewportSize({width:2048,height:1167})
 // A settings page is one long scroll inside the app frame, so the window grows to show all of it.
 async function wholePage(){await page.setViewportSize({width:2048,height:1167});const height=await page.locator('main').evaluate(main=>main.scrollHeight+window.innerHeight-main.clientHeight);await page.setViewportSize({width:2048,height:Math.min(Math.max(height,1167),7000)});await page.waitForTimeout(200)}
 await go('/libraries/1/configure');await expect(page.locator('[data-library-summary]')).toBeVisible();await wholePage();await shot('library-configure')
 for(const [route,name]of[['files','library-choose-files'],['video','library-encode'],['audio','library-audio'],['checks','library-checks'],['schedule','library-automation']]){await go('/libraries/1/configure/'+route);await wholePage();await shot(name)}
 await page.getByRole('radio',{name:'Replace the original automatically',exact:true}).click();await expect(page.getByRole('dialog',{name:'Do you really, really mean it?'})).toBeVisible();await shot('auto-accept-confirmation','dialog');await page.keyboard.press('Escape')
 await page.setViewportSize({width:2048,height:1167});await go('/libraries/1/configure');await page.getByRole('button',{name:/^Candidates/}).click();await shot('library-candidates');await page.getByRole('button',{name:/^Excluded/}).click();await shot('library-excluded')
 await page.setViewportSize({width:1440,height:1000})
 await go('/inventory');await expect(page.getByRole('link',{name:/Lumen Coast.mkv/})).toBeVisible();await shot('inventory',null);await shot('inventory-main');await page.getByRole('link',{name:/Lumen Coast.mkv/}).click();await expect(page.locator('[data-file-details]')).toBeVisible();await shot('inventory-detail')
 await page.getByRole('link',{name:'Optimise this file…',exact:true}).click();await expect(page.locator('[data-one-file-plan]')).toBeVisible();await page.setViewportSize({width:1440,height:1500});await shot('optimise-file');await page.setViewportSize({width:1440,height:1000})
 await page.route('**/api/libraries',route=>json(route,[...f.libraries,f.duplicateArchive]))
 await page.route('**/api/media/*/thumbnail',route=>route.fulfill({contentType:'image/svg+xml',body:f.artwork(['1','3'].includes(new URL(route.request().url()).pathname.split('/')[3])?'1':'3')}))
 await page.setViewportSize({width:1440,height:3200});await go('/libraries/1/duplicates');await page.reload();await expect(page.getByText('Archive/Lumen Coast copy.mkv',{exact:true})).toBeVisible();await shot('exact-copies','.duplicate-view')
 await page.unroute('**/api/libraries');await page.unroute('**/api/media/*/thumbnail');await page.setViewportSize({width:1440,height:1000})
 await go('/queue');await expect(page.getByRole('region',{name:'Working now'})).toBeVisible();await shot('queue',null);await shot('queue-main');await shot('queue-working-job','[aria-label="Working now"]');await page.getByRole('region',{name:'Working now'}).getByRole('link',{name:'View job',exact:true}).click();await expect(page.locator('[data-job-details]')).toBeVisible();await shot('queue-detail');await go('/queue')
 await page.locator('#queue-job-2').click();await expect(page.locator('[data-job-result="passed"]')).toBeVisible();await page.setViewportSize({width:1440,height:1500});await shot('job-result');await go('/queue');await page.setViewportSize({width:1440,height:1000})
 await page.setViewportSize({width:390,height:1000});await shot('queue-mobile',null);await page.setViewportSize({width:1440,height:1000})
 await page.route('**/api/libraries',route=>json(route,f.libraries.map(library=>library.id===1?{...library,autoEnqueueEnabled:true,autoReplace:true}:library)))
 await go('/schedule');await expect(page.getByRole('region',{name:'Auto-optimise windows'})).toBeVisible();await shot('schedule');await page.unroute('**/api/libraries')
 await go('/quarantine');await shot('quarantine',null);await shot('quarantine-main');await page.setViewportSize({width:1440,height:1720});await go('/quarantine/1');await expect(page.locator('[data-quarantine-review]')).toBeVisible();await expect.poll(()=>page.locator('video').evaluateAll(videos=>videos.every(v=>v.readyState>=2))).toBe(true);await page.getByRole('button',{name:'Play both',exact:true}).click();await page.waitForTimeout(250);await page.getByRole('button',{name:'Pause both',exact:true}).click();await expect.poll(()=>page.locator('video').evaluateAll(videos=>videos.every(v=>!v.seeking))).toBe(true);await shot('quarantine-review');await page.getByRole('heading',{name:'Verification',exact:true}).scrollIntoViewIfNeeded();await shot('quarantine-verification','section:has(> div > #quarantine-verification)');await page.setViewportSize({width:1440,height:1000})
 await go('/settings');await shot('settings')
 for(const [room,name]of[['encoding','settings-general'],['files','settings-files'],['media-servers','settings-connections'],['download-managers','settings-downloads'],['notifications','settings-notifications'],['workers','settings-workers'],['system','settings-system']]){await go('/settings/'+room);await expect(page.getByRole('navigation',{name:'Breadcrumb'})).toBeVisible();if(room==='encoding')await page.locator('.workload-details summary').click();await shot(name)}
 await go('/settings/system');await page.getByRole('heading',{name:'Tools',exact:true}).scrollIntoViewIfNeeded();await shot('settings-tools','[data-config-section]:has(h2:text-is("Tools"))');await aliases('settings-tools',['tools']);await page.getByRole('heading',{name:'Hardware acceleration',exact:true}).scrollIntoViewIfNeeded();await page.locator('#global-hardware').evaluate(el=>el.scrollIntoView({block:'start'}));await page.waitForTimeout(100);const hardwareBounds=await page.locator('#global-hardware').boundingBox(),encoderBounds=await page.locator('#global-encoders').boundingBox();await page.screenshot({path:resolve(output,`optimisarr-settings-hardware-${scheme}.png`),clip:{x:hardwareBounds.x,y:hardwareBounds.y,width:hardwareBounds.width,height:encoderBounds.y+encoderBounds.height-hardwareBounds.y},animations:'disabled'});captured.push(`optimisarr-settings-hardware-${scheme}.png`)
 await page.getByRole('heading',{name:'Backup & restore',exact:true}).scrollIntoViewIfNeeded();await shot('settings-backup','[data-config-section]:has(h2:text-is("Backup & restore"))')
 await go('/settings/system');await shot('settings-logging','#logging')
 await go('/queue');await page.locator('#queue-job-2').click();await page.locator('[data-job-log]').getByRole('button',{name:'Open log'}).click();await expect(page.locator('[data-log-attempt="2"]')).toBeVisible();await page.locator('[data-log-dialog] details summary').first().click();await page.locator('[data-log-dialog] [role=region]').evaluate(body=>{body.scrollTop=0});await shot('job-log','[data-log-dialog]')
 await page.setViewportSize({width:390,height:1000});await shot('job-log-mobile','[data-log-dialog]');await page.locator('[data-log-dialog]').getByRole('button',{name:'Close'}).click();await page.setViewportSize({width:1440,height:1000});await go('/settings/system')
 await page.setViewportSize({width:1440,height:1250});await go('/libraries/1/quality-check');await expect(page.getByRole('button',{name:'Prepare blind samples'})).toBeVisible();await shot('personal-quality-check');await page.getByRole('button',{name:'Prepare blind samples'}).click();await expect(page.locator('video')).toBeVisible();await expect.poll(()=>page.locator('video').evaluate(v=>v.readyState>=2)).toBe(true);await shot('personal-quality-video');await go('/libraries/4/quality-check');await page.getByRole('button',{name:'Prepare blind samples'}).click();await expect(page.locator('main img').first()).toBeVisible();await shot('personal-quality-image')
 specialJob=f.audioJob;await page.route('**/api/jobs?*',route=>json(route,[f.audioJob]));await page.route('**/api/jobs',route=>json(route,[f.audioJob]));
 await page.setViewportSize({width:1440,height:1000});await go(`/queue/${f.audioJob.id}`);
 await expect(page.getByRole('region',{name:'Audio quality report',exact:true})).toBeVisible();await shot('audio-report','[aria-label="Audio quality report"]')
 await go('/libraries/4/configure/images');await expect(page.locator('#library-image-quality').getByRole('button',{name:'Very good',exact:true})).toHaveAttribute('aria-pressed','true');await shot('image-quality-settings','#library-image-quality')
 specialJob=f.imageQualityJob;await page.route('**/api/jobs?*',route=>json(route,[f.imageQualityJob]));await page.route('**/api/jobs',route=>json(route,[f.imageQualityJob]));
 await go(`/queue/${f.imageQualityJob.id}`);await expect(page.getByRole('region',{name:'Image quality report',exact:true})).toBeVisible();await shot('image-quality-report','[aria-label="Image quality report"]')
 await go('/libraries/3/configure/audio');await expect(page.locator('[data-audio-encoding-preset]')).toBeVisible();await shot('audio-encoding-presets','[data-setting-row]:has([data-audio-encoding-preset])')
 await expect(page.locator('#library-audio-quality input[type=range]')).toHaveValue('2');await shot('audio-quality-settings','#library-audio-quality')
 specialJob=f.audioGatedJob;await page.route('**/api/jobs?*',route=>json(route,[f.audioGatedJob]));await page.route('**/api/jobs',route=>json(route,[f.audioGatedJob]));
 await go(`/queue/${f.audioGatedJob.id}`);await expect(page.getByRole('region',{name:'Audio quality report',exact:true})).toContainText('Blocked');await shot('audio-gate','[aria-label="Audio quality report"]')

 specialJob=f.soundtrackJob;await page.route('**/api/jobs?*',route=>json(route,[f.soundtrackJob]));await page.route('**/api/jobs',route=>json(route,[f.soundtrackJob]));
 await page.setViewportSize({width:1440,height:1900});await go(`/queue/${f.soundtrackJob.id}`);await page.reload();await expect(page.locator('main .page-pending')).toHaveCount(0,{timeout:15_000});
 await expect(page.locator('[aria-label="Soundtrack quality report"]')).toContainText('Director commentary');
 await shot('soundtrack-report','[aria-label="Soundtrack quality report"]');
 specialJob={...f.jobs[4],id:45,savedElsewhereOutput:true,mediaKind:'Video',sourceSizeBytes:f.files[4].sizeBytes,outputSizeBytes:3_040_000_000};await page.route('**/api/jobs?*',route=>json(route,[specialJob]));await page.route('**/api/jobs',route=>json(route,[specialJob]));
 await page.setViewportSize({width:1440,height:1000});await go(`/queue/${specialJob.id}`);await page.reload();await expect(page.locator('main .page-pending')).toHaveCount(0,{timeout:15_000});
 await expect(page.locator('[data-job-compare]')).toBeVisible();await expect.poll(()=>page.locator('[data-job-compare] video').evaluateAll(videos=>videos.every(v=>v.readyState>=2))).toBe(true);
 await page.locator('[data-job-compare]').getByRole('button',{name:'Play both',exact:true}).click();await page.waitForTimeout(250);await page.locator('[data-job-compare]').getByRole('button',{name:'Pause both',exact:true}).click();await expect.poll(()=>page.locator('[data-job-compare] video').evaluateAll(videos=>videos.every(v=>!v.seeking))).toBe(true);
 await shot('job-compare','[data-job-compare]');
 specialJob=null;
 await page.route('**/api/libraries',route=>json(route,f.libraries.map(library=>library.id===1?{...library,
   soundtrackQualityReportingEnabled:true,soundtrackQualityGateEnabled:true,maximumSoundtrackQualityDistance:0.002}:library)));
 await go('/libraries/1/configure/audio');await expect(page.locator('#library-soundtrack-quality input[type=range]')).toHaveValue('2');
 await shot('soundtrack-quality-settings','#library-soundtrack-quality');
 await page.unroute('**/api/jobs?*');await page.unroute('**/api/jobs');await page.unroute('**/api/libraries');queueStatus=f.playbackQueue
 await page.reload()
 await go('/queue');await expect(page.locator('.status-strip-reason')).toContainText('Lumen Coast');await expect(page.locator('.playback-holds').first()).toContainText('Taylor on Living room TV');await expect(page.locator('.playback-holds img.opacity-100')).toHaveCount(3);await shot('queue-playback',null)
 await page.setViewportSize({width:390,height:1000});await shot('queue-playback-mobile',null);await page.setViewportSize({width:1440,height:1000})
 await go('/schedule');await expect(page.locator('.playback-holds').first()).toContainText('Night Survey');await shot('schedule-playback')
 await go('/settings/media-servers');await page.getByRole('button',{name:'Edit',exact:true}).click()
 const viewers=page.getByRole('checkbox',{name:/Show who is watching/});await expect(viewers).toBeChecked();await viewers.uncheck();await shot('settings-viewer-privacy')
 await page.getByRole('button',{name:'Save changes',exact:true}).click();await expect(page.getByText('viewers hidden',{exact:true})).toBeVisible();await expect(page.locator('.status-strip-reason')).toContainText('Lumen Coast');await expect(page.locator('.status-strip-reason')).not.toContainText('Taylor');await shot('settings-viewers-hidden','#global-media-servers ul')
 await go('/queue');await expect(page.locator('.playback-holds').first()).not.toContainText('Taylor');await expect(page.locator('.playback-holds').first()).toContainText('Lumen Coast');await shot('queue-playback-private',null)
 // Show the last finished file and daily chart together on a quiet phone dashboard.
 queueStatus={...f.queue,runningJobs:0,workloadLanes:f.queue.workloadLanes.map(lane=>({...lane,active:0,waiting:0}))}
 await page.route('**/api/jobs?*',route=>json(route,[]))
 await page.route('**/api/jobs',route=>json(route,[]))
 await page.route('**/api/stats',route=>json(route,{...f.stats,running:0,queued:0,readyToReplace:0}))
 await page.setViewportSize({width:390,height:1000})
 await page.reload()
 await go('/')
 await expect(page.getByRole('region',{name:'Last finished'})).toBeVisible()
 await expect(page.locator('.saved-day-bar').first()).toBeVisible()
 await expect(page.locator('.status-strip-label')).toHaveText('Idle')
 const phoneHeight=await page.locator('main').evaluate(main=>main.scrollHeight+window.innerHeight-main.clientHeight)
 await page.setViewportSize({width:390,height:phoneHeight})
 await expect(page.locator('main [data-thumbnail] img.opacity-100').first()).toBeVisible()
 await shot('dashboard-mobile',null)
 if(errors.length)throw Error('UI errors: '+errors.join('\n'))
 if(unexpected.size)throw Error('Unmocked requests: '+[...unexpected].join(', '))
 await context.close()
 }
 await writeFile(resolve(output,'web-screenshot-manifest.json'),JSON.stringify({
  description:'Captured from the current local UI using fabricated API responses and original vector artwork. No production data or third-party media.',
  command:'cd web && node scripts/capture-docs.mjs',applicationVersion:f.applicationVersion,capturedOn:new Date().toISOString().slice(0,10),
  uiRevision:execFileSync('git',['rev-parse','HEAD'],{cwd:web,encoding:'utf8'}).trim(),
  uiWorkingTreeModified:execFileSync('git',['status','--porcelain','--','web/src','web/scripts'],{cwd:resolve(web,'..'),encoding:'utf8'}).trim().length>0,
  viewport:{width:1440,height:1000},libraryViewport:{width:2048,height:1167},mobileViewport:{width:390,height:1000},reviewViewport:{width:1440,height:1720},qualityViewport:{width:1440,height:1250},
  schemes,
  images:captured,
  sha256:Object.fromEntries(await Promise.all(captured.map(async file=>[file,createHash('sha256').update(await readFile(resolve(output,file))).digest('hex')]))),
 },null,2)+'\n')
 }
}finally{await browser?.close();server.kill('SIGTERM')}
