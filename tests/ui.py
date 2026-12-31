"""Run from the root with Python, Playwright and Chromium."""
import csv
from functools import partial
from http.server import SimpleHTTPRequestHandler, ThreadingHTTPServer
import shutil
import threading
from playwright.sync_api import sync_playwright, expect

server = ThreadingHTTPServer(("127.0.0.1", 0), partial(SimpleHTTPRequestHandler, directory="ui"))
threading.Thread(target=server.serve_forever, daemon=True).start()
errors = []
with sync_playwright() as pw:
    browser = pw.chromium.launch(executable_path=shutil.which("chromium"))
    p = browser.new_page(viewport={"width": 1360, "height": 865})
    p.set_default_timeout(4500)
    p.on("pageerror", lambda e: errors.append(str(e)))
    p.add_init_script("""window.events=[];window.chrome.webview={
        postMessage(m){events.push(m);if(m.type==="rgbApply"||m.type==="rgbCheck")setTimeout(()=>receive({type:"rgbAck",action:m.type}),5)},
        addEventListener(type, fn){window.receive=data=>fn({data})}
    }""")
    p.goto(f"http://127.0.0.1:{server.server_port}/")
    p.wait_for_selector(".tower")
    assert p.locator(".fan").count() == 0
    p.click(".hwStrip [data-components]")
    assert p.evaluate('events.some(m=>m.type==="components")')
    p.evaluate("receive({type:'packages',pawn:true,rgb:true});receive({type:'rgbError',reason:'Offline'})")
    p.click('nav [data-page="2"]')
    p.click("#startRgb")
    assert p.evaluate('events.some(m=>m.type==="openRgb")')
    p.click('nav [data-page="3"]')
    p.click("[data-sensors]")
    assert p.evaluate('events.some(m=>m.type==="sensorAccess")')
    p.click('nav [data-page="0"]')
    p.evaluate("""receive({type:'machine', board:'Test Mainboard',cpu:'CPU',gpu:'Test GPU'});
        receive({type:'load',cpu:34,ram:55});
        receive({type:'rgbDevices',devices:[
          {kind:2,animated:false,mode:'Static',name:'GPU <test>',zones:[{name:'Edge',count:3}]},
          {kind:0,animated:true,mode:'Direct',name:'Mainboard',zones:[{name:'ARGB Header',count:20},{name:'Onboard',count:2}]}
        ]})""")
    assert "34%" in p.inner_text("#cpuLoad")
    assert "Test GPU" in p.inner_text("#devices")
    p.click('nav [data-page="2"]')
    assert p.locator("[data-map]").count()==3
    assert not p.evaluate('events.some(m=>m.type==="rgbApply")')
    p.click('[data-profile="3"]')
    p.once("dialog",lambda d:d.dismiss())
    p.click("#applyRgb")
    assert not p.evaluate('events.some(m=>m.type==="rgbApply")')
    p.click("#restoreLight")
    assert p.locator('[data-profile="3"]').get_attribute("class")=="selected"
    p.click("#applyRgb")
    expect(p.locator("#rgbStatus")).to_contain_text("подтвердил")
    assert p.evaluate('events.filter(m=>m.type==="rgbApply").at(-1).colors')==[[0x8c74d9],[0x46c6b2,0x46c6b2]]
    def wait_js(predicate,arg=None):
        for _ in range(90):
            if p.evaluate(predicate,arg):
                return
            p.wait_for_timeout(40)
        raise AssertionError(predicate)
    def check_frame(colors):
        wait_js('expected => JSON.stringify(events.filter(m=>m.type==="rgbApply").at(-1).colors)===JSON.stringify(expected)',arg=colors)
    # Both headers follow the same group until one gets a direct colour.
    p.select_option('[data-map="1"][data-index="1"]',"0")
    p.fill('[data-output="1"][data-index="1"]',"#ff0000")
    expect(p.locator('[data-map="1"][data-index="1"]')).to_have_value("custom")
    check_frame([[0x8c74d9],[0x46c6b2,0xd90000]])
    p.fill("#color","#0000ff")
    check_frame([[0x8c74d9],[0xd9,0xd90000]])
    p.click('[data-toggle="sync"]')
    check_frame([[0xd9],[0xd9,0xd9]])
    p.click('[data-toggle="sync"]')
    check_frame([[0x8c74d9],[0xd9,0xd90000]])
    p.click('.zoneList [data-zone="2"]')
    expect(p.locator(".groupHint")).to_contain_text("Только схема")
    p.click('.zoneList [data-zone="0"]')
    expect(p.locator(".groupHint")).to_contain_text("ARGB Header")
    assert p.evaluate("bindOutputs([...rgb.devices].reverse())[0]")==[0,"#ff0000"]
    p.select_option("#fadeMs","300")
    p.select_option("#fx","3")
    wait_js('()=>events.some(m=>m.type==="rgbApply" && m.waveDepth===100 && m.verify)')
    p.select_option("#fx","0")
    wait_js('()=>events.filter(m=>m.type==="rgbApply").at(-1).waveDepth===0')
    before=p.evaluate("events.length")
    p.fill('.rgbDevice [data-level="0"][data-index="0"]',"0")
    check_frame([[0],[0xd9,0xd90000]])
    # Simulate dragging through multiple targets before a fade can finish.
    for percent in [90,80,70,60]:
        p.fill('.rgbDevice [data-level="1"][data-index="0"]',str(percent))
        p.wait_for_timeout(85)
    assert p.evaluate('events.filter(m=>m.type==="rgbApply").at(-1).colors[1][0]') < 217
    p.fill('.rgbDevice [data-level="1"][data-index="0"]',"50")
    check_frame([[0],[0x6c,0xd90000]])
    assert p.evaluate('n=>events.slice(n).some(m=>m.type==="rgbApply" && !m.verify && m.colors[1][0]>108 && m.colors[1][0]<217)',before)
    expect(p.locator("#rgbStatus")).to_have_text("OpenRGB подтвердил цвет")
    p.select_option("#fadeMs","0")
    expect(p.locator('.split [data-level="1"][data-index="0"]')).to_have_value("50")
    p.select_option('[data-map="1"][data-index="1"]',"6")
    p.click('.zoneList [data-zone="6"]')
    expect(p.locator(".groupHint")).to_contain_text("Onboard")
    p.fill("#color","#ff0000")
    check_frame([[0],[0x6c,0xd90000]])
    p.fill('.rgbDevice [data-level="0"][data-index="0"]',"100")
    check_frame([[0x8c74d9],[0x6c,0xd90000]])
    p.click('[data-toggle="light"]')
    expect(p.locator("#effect")).to_have_text("Выключено")
    check_frame([[0],[0,0]])
    expect(p.locator("#rgbStatus")).to_contain_text("выключение")
    p.click('[data-toggle="light"]')
    expect(p.locator("#rgbStatus")).to_have_text("OpenRGB подтвердил цвет")
    p.click('[data-profile="1"]')
    p.evaluate("receive({type:'rgbError',reason:'Connection lost'})")
    expect(p.locator("#rgbStatus")).to_contain_text("Connection lost")
    p.click('nav [data-page="1"]')
    p.select_option("#draftProfile","0")
    p.locator('[data-point="2"]').press("ArrowUp")
    expect(p.locator('[data-point="2"]')).to_have_attribute("aria-valuenow","48")
    p.fill('[data-field="down"]',"13")
    p.select_option("#draftProfile","2")
    expect(p.locator('[data-point="2"]')).to_have_attribute("aria-valuenow","80")
    p.select_option("#draftProfile","0")
    expect(p.locator('[data-point="2"]')).to_have_attribute("aria-valuenow","48")
    assert not p.evaluate('events.some(m=>m.type==="fanApply")')
    p.evaluate("receive({type:'fans',enabled:true,names:['Silent.json',null,null,null],options:['Silent.json','Games.json']})")
    p.click('nav [data-page="1"]')
    expect(p.locator("#autoSwitch")).to_be_disabled()
    p.evaluate("""receive({type:'sensors', temps:[0,59,null,null],board:31,drive:39,
        fans:[{name:'Pump',rpm:2190,id:'/fan/1'}]})""")
    p.click("#pumpPanel")
    p.select_option("#pumpSource","/fan/1")
    expect(p.locator("#pumpSpeed")).to_have_text("2190 RPM")
    p.click("#generateFans")
    assert p.evaluate('events.filter(m=>m.type==="fanGenerate").at(-1).curves.common[0].curve[2]')==48
    assert p.evaluate('events.filter(m=>m.type==="fanGenerate").at(-1).curves.common[0].down')==13
    assert p.evaluate('events.filter(m=>m.type==="fanGenerate").at(-1).choice')=="/fan/1"
    p.evaluate("""window.liveFans=()=>receive({type:'sensors',temps:[60,58,null,null],fans:[
      {name:'CPU Fan',rpm:1350,id:'/lpc/board/fan/0'},
      {name:'System Fan #3',rpm:650,id:'/lpc/board/fan/3'},
      {name:'Pump',rpm:2220,id:'/lpc/board/fan/1'},
      {name:'GPU',rpm:1000,id:'/gpu/fan/0'}]});liveFans()""")
    expect(p.locator("#draftFan option")).to_have_count(3)
    p.select_option("#draftFan","/lpc/board/fan/0")
    def drag_control(selector,dx,dy):
        loc=p.locator(selector)
        loc.scroll_into_view_if_needed()
        box=loc.bounding_box()
        x=box["x"]+box["width"]/2
        y=box["y"]+box["height"]/2
        p.mouse.move(x,y)
        p.mouse.down()
        p.mouse.move(x+dx,y+dy,steps=6)
        p.mouse.up()
    drag_control('[data-point="0"]',0,-44)
    assert int(p.input_value('[data-speed="0"]'))>40
    assert p.input_value('[data-speed="0"]')==p.input_value('[data-speed="1"]')
    drag_control('[data-speed="2"]',10,0)
    assert int(p.input_value('[data-speed="2"]'))>60
    drag_control('[data-field="hyst"]',50,0)
    assert int(p.input_value('[data-field="hyst"]'))>4
    p.fill('[data-speed="1"]',"30")
    expect(p.locator('[data-speed="0"]')).to_have_value("30")
    for t in (29,33,44,48,60,69):
        p.select_option("#insertTemp",str(t))
        p.click("#insertPoint")
    expect(p.locator("[data-speed]")).to_have_count(11)
    assert not p.locator("#insertPoint").count()
    p.fill('[data-speed="1"]',"25")
    p.select_option("#deleteTemp","44")
    p.click("#deletePoint")
    expect(p.locator("[data-point]")).to_have_count(10)
    p.select_option("#draftProfile","1")
    expect(p.locator("[data-point]")).to_have_count(5)
    p.select_option("#draftProfile","0")
    expect(p.locator('[data-speed="1"]')).to_have_value("25")
    p.evaluate("liveFans()")
    p.select_option("#draftFan","/lpc/board/fan/3")
    expect(p.locator('[data-speed="0"]')).to_have_value("40")
    p.click("#tuneDraft")
    expect(p.locator("#tuneNote")).to_contain_text("рассчитана")
    p.click("#generateFans")
    values=p.evaluate('events.filter(m=>m.type==="fanGenerate").at(-1).curves')
    assert values['individual']['/lpc/board/fan/0'][0]['temps']==[25,29,33,40,48,55,60,65,69,73,78]
    assert values['selected']=='/lpc/board/fan/3'
    assert values['individual']['/lpc/board/fan/0'][0]['curve']!=values['individual']['/lpc/board/fan/3'][0]['curve']
    p.evaluate("""receive({type:'sensors',temps:[0,59,null,null],board:31,drive:39,fans:[]})""")
    p.click("nav [data-page='0']")
    expect(p.locator("#temp0")).to_have_text("—")
    expect(p.locator("#temp2")).to_have_text("31")
    expect(p.locator("#probe2")).to_have_text("SYSTEM")
    expect(p.locator("#temp3")).to_have_text("39")
    p.click("nav [data-page='1']")
    p.evaluate("receive({type:'fans',enabled:true,ready:true,names:[null,'Silent.json','Games.json',null],options:['Silent.json','Games.json']})")
    p.select_option("#autoSource","gpu")
    p.fill("#autoLimit","63")
    p.click("#autoSwitch")
    assert p.evaluate('events.filter(m=>m.type==="fanAuto").at(-1)')==dict(type="fanAuto",index=1,choice="63")
    p.evaluate("receive({type:'fans',enabled:true,ready:true,auto:true,requested:2,threshold:63,gpuOnly:true})")
    p.click('[data-profile="0"]')
    assert not p.evaluate('events.some(m=>m.type==="fanApply")')
    p.click("#autoSwitch")
    assert p.evaluate('events.some(m=>m.type==="fanAutoStop")')
    p.evaluate("receive({type:'fans',enabled:true,names:['Silent.json',null,null,null],options:['Silent.json','Games.json']})")
    p.select_option('[data-choice="2"]',"1")
    assert p.evaluate('events.filter(m=>m.type==="fanChoose").at(-1).choice') == "Games.json"
    p.click('[data-profile="0"]')
    assert p.evaluate('events.filter(m=>m.type==="fanApply").at(-1).index')==0
    p.click('[data-profile="1"]')
    p.click('nav [data-page="3"]')
    with p.expect_download() as report:
        p.click("#diagnostics")
    assert "Test GPU" in report.value.path().read_text(encoding="utf-8-sig")
    p.click('[data-live="0"]')
    p.click('nav [data-page="0"]')
    assert p.locator(".fan").count() == 4
    p.click("#panic")
    assert p.locator(".fan b:last-child").all_text_contents() == ["100%"] * 4
    p.click("#panic")
    p.click('[data-profile="3"]')
    assert "Ночной" in p.inner_text("#effect")
    p.click('[data-profile="1"]')
    p.click('[data-channel="0"]')
    point = p.locator('[data-point="2"]')
    y = float(point.get_attribute("cy"))
    point.press("ArrowUp")
    assert float(point.get_attribute("cy")) < y
    box = point.bounding_box()
    p.mouse.move(box["x"]+box["width"]/2, box["y"]+box["height"]/2)
    p.mouse.down()
    p.mouse.move(box["x"], box["y"]-10)
    p.mouse.up()
    assert float(point.get_attribute("cy")) < y-5
    p.click('[data-toggle="manual"]')
    p.locator('[data-field="fixed"]').press("ArrowRight")
    p.reload()
    p.click('nav [data-page="3"]')
    p.click('[data-live="0"]')
    p.click('nav [data-page="1"]')
    assert p.input_value('[data-field="fixed"]') == "51"
    p.click('nav [data-page="2"]')
    p.click('.zoneList [data-zone="2"]')
    p.click('[data-toggle="sync"]')
    assert len(set(p.locator(".zoneList i").evaluate_all("els=>els.map(e=>e.style.background)"))) == 1
    p.select_option("#fx", "1")
    p.click('nav [data-page="3"]')
    p.select_option("#fault","2")
    expect(p.locator("#alert")).to_contain_text("Перегрев")
    p.click('[data-toggle="recording"]')
    p.wait_for_selector("#export:enabled")
    with p.expect_download() as info:
        p.click("#export")
    with info.value.path().open(encoding="utf-8-sig") as file:
        rows = list(csv.DictReader(file))
    assert len(rows)>=4 and rows[1]["pwm_applied_pct"]=="100" and rows[1]["source"]=="simulation"
    p.on("dialog", lambda d: d.accept())
    p.click('[data-live="1"]')
    p.evaluate("""receive({type:'sensors', temps:[62,47,null,33],fans:[{name:'CPU',rpm:993,id:'/cpu/0'}]})""")
    p.click('nav [data-page="0"]')
    expect(p.locator("#temp0")).to_have_text("62")
    assert p.inner_text("#temp2")=="—" and "993" in p.inner_text("#fans")
    assert p.is_disabled("#panic")
    expect(p.locator("#temp0")).to_have_text("—",timeout=5500)
    assert "993" not in p.inner_text("#fans")
    for width in [980,1120,1360]:
        p.set_viewport_size({"width":width,"height":800})
        for i in range(4):
            p.click(f'nav [data-page="{i}"]')
            assert p.evaluate("document.documentElement.scrollWidth <= innerWidth"),(width,i)
    assert not errors, errors
    browser.close()
server.shutdown()
print("UI smoke test passed")
