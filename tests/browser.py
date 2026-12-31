"""Optional browser acceptance test: pip install playwright && playwright install chromium."""
from pathlib import Path
import sys
import tempfile
from playwright.sync_api import sync_playwright, expect
from smoke import Gateway, upstream


def verify(page, gateway, mock, screenshots):
    errors=[]
    page.on('pageerror',lambda error: errors.append(str(error)))
    page.set_default_timeout(5000)
    page.goto(gateway.url)
    page.get_by_role('button',name='Sign in').wait_for()
    page.screenshot(path=str(screenshots/'login.png'))
    page.locator('input[name=key]').fill(gateway.admin)
    page.get_by_role('button',name='Sign in').click()
    expect(page.locator('.start')).to_be_visible()

    def configure(fields):
        page.locator('.start button').click()
        for name,value in fields.items():
            page.locator('dialog input[name='+name+']').fill(value)
        if 'url' in fields:
            for protocol in ['responses','messages']:
                page.locator(f'dialog input[value={protocol}]').check()
        page.locator('dialog .primary').click()
        expect(page.locator('dialog')).to_have_count(0)

    configure(dict(name='Lab',url=f'http://127.0.0.1:{mock.server_port}/v1',secret='local-only'))
    configure(dict(name='Example',**{'in':'1.50','out':'5'}))
    configure(dict(upstream='upstream-model'))
    configure(dict(name='Client'))
    expect(page.locator('.secret')).to_be_visible()
    page.get_by_role('button',name='Done').click()
    expect(page.locator('.start')).to_have_count(0)
    page.get_by_role('button',name='Open Playground').click()
    page.locator('.composer textarea').fill('Hello')
    page.locator('.composer textarea').press('Enter')
    expect(page.locator('article.assistant p')).to_have_text('你好')
    expect(page.locator('.composer textarea')).to_be_enabled()
    assert page.locator('.composer').evaluate('e=>e.getBoundingClientRect().bottom<=innerHeight')
    page.screenshot(path=str(screenshots/'playground.png'))
    page.locator('nav').get_by_text('Usage logs').click()
    expect(page.locator('tbody tr')).to_have_count(1)
    expect(page.locator('tbody')).to_contain_text('$0.000023')
    page.locator('nav').get_by_text('Overview').click()
    expect(page.locator('.stats b').first).to_have_text('1')
    page.screenshot(path=str(screenshots/'overview.png'))
    page.locator('nav').get_by_text('Playground').click()
    page.get_by_title('Regenerate').click()
    expect(page.locator('article.assistant small').first).to_have_text('2/2')
    page.get_by_title('Previous branch').click()
    expect(page.locator('article.assistant small').first).to_have_text('1/2')
    page.get_by_title('Edit and fork').click()
    page.locator('.composer textarea').fill('Edited')
    page.locator('.composer textarea').press('Enter')
    expect(page.locator('article.user p')).to_have_text('Edited')
    expect(page.locator('.composer textarea')).to_be_enabled()
    page.reload()
    expect(page.locator('article.user p')).to_have_text('Edited')
    page.locator('article.user').get_by_title('Previous branch').click()
    expect(page.locator('article.user p')).to_have_text('Hello')
    page.locator('article.user').get_by_title('Next branch').click()
    expect(page.locator('article.user p')).to_have_text('Edited')
    page.set_viewport_size({'width':390,'height':844})
    assert page.evaluate('document.documentElement.scrollWidth<=innerWidth')
    page.set_viewport_size({'width':1360,'height':860})
    page.get_by_title('New chat').click()
    page.get_by_title('Options').click()
    page.locator('.options select').select_option('responses')
    page.locator('.composer textarea').fill('Responses')
    page.locator('.composer textarea').press('Enter')
    expect(page.locator('article.assistant p')).to_have_text('Responded')
    expect(page.locator('.composer textarea')).to_be_enabled()
    assert mock.requests[-1][2]['input'][0]['content']=='Responses'
    page.locator('.options select').select_option('messages')
    page.locator('.options input[type=checkbox]').uncheck()
    page.locator('.composer textarea').fill('Messages')
    page.locator('.composer textarea').press('Enter')
    expect(page.locator('article.assistant p').last).to_have_text('Message')
    expect(page.locator('.composer textarea')).to_be_enabled()
    assert len(mock.requests[-1][2]['messages'])==3
    page.get_by_title('Inspect').click()
    expect(page.locator('.inspect')).to_contain_text('/v1/messages')
    page.locator('nav').get_by_text('Overview').click()
    page.locator('header button').last.click()
    page.get_by_text('中文').click()
    expect(page.locator('h1')).to_have_text('概览')
    page.set_viewport_size({'width':390,'height':844})
    page.screenshot(path=str(screenshots/'mobile.png'),full_page=True)
    for name in ['模型','渠道','用户','API 密钥','账户流水','使用日志','概览']:
        page.locator('header .mobile').click()
        page.locator('nav').get_by_text(name,exact=True).click()
        expect(page.locator('h1')).to_have_text(name)
        assert page.evaluate('document.documentElement.scrollWidth<=innerWidth'), name
    gateway.change('users',name='BrowserUser',password='example-password',unlimited=True)
    page.goto(gateway.url+'/monitor')
    page.locator('[name=pool-name]').fill('BrowserPool')
    assert page.locator('[name=pool-name]').evaluate('e=>e.clientWidth>=150')
    assert page.locator('.pool-fields').evaluate('e=>e.scrollWidth<=e.clientWidth')
    page.locator('.pool-fields').screenshot(path=str(screenshots/'pool-fields.png'))
    page.locator('#save-pool').click()
    expect(page.get_by_role('cell',name='BrowserPool',exact=True)).to_be_visible()
    page.reload()
    expect(page.get_by_role('cell',name='BrowserPool',exact=True)).to_be_visible()
    page.set_viewport_size({'width':1360,'height':860})
    page.screenshot(path=str(screenshots/'monitor.png'))
    page.context.clear_cookies()
    page.goto(gateway.url+'/monitor')
    page.locator('input[name=name]').fill('BrowserUser')
    page.locator('input[name=key]').fill('example-password')
    page.locator('input[name=key]').press('Enter')
    expect(page.locator('.composer textarea')).to_be_enabled()
    expect(page.locator('article')).to_have_count(0)
    page.locator('.composer textarea').fill('Hi')
    page.locator('.composer textarea').press('Enter')
    expect(page.locator('article.assistant p')).to_have_text('你好')
    expect(page.locator('.composer textarea')).to_be_enabled()
    assert not errors,errors
    print('PASS setup wizard, model, key, Playground, logs, pricing, Chinese/English, mobile navigation')


if __name__=='__main__':
    folder=Path('artifacts/screenshots')
    folder.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory() as tmp,upstream() as mock, sync_playwright() as pw:
        with Gateway(Path(sys.argv[1]).resolve(), Path(tmp), True).run() as gateway:
            browser=pw.chromium.launch()
            try:
                verify(browser.new_page(locale='en-US',viewport={'width':1360,'height':860}),gateway,mock,folder)
            finally:
                browser.close()
