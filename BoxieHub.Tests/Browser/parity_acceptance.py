"""Real desktop/mobile browser acceptance. Uses and deletes a synthetic account only.
Run with BOXIE_TEST_ORIGIN pointing at an isolated staging instance.
Requires playwright and installed Microsoft Edge. Never links cloud credentials.
"""
from pathlib import Path
import base64, json, math, os, re, secrets, struct, tempfile, uuid, wave
from playwright.sync_api import sync_playwright, expect

origin = os.environ['BOXIE_TEST_ORIGIN'].rstrip('/')
artifacts = Path(os.environ.get('BOXIE_BROWSER_ARTIFACTS', tempfile.mkdtemp(prefix='boxie-browser-')))
artifacts.mkdir(parents=True, exist_ok=True)
email = 'parity-browser-' + uuid.uuid4().hex[:12] + '@example.invalid'
password = secrets.token_urlsafe(24) + 'aA1!'

with tempfile.TemporaryDirectory(prefix='boxie-album-fixture-') as temporary:
    album_folder = Path(temporary) / 'Story collection'
    nested = album_folder / 'Nested adventures'
    hidden = album_folder / 'Parent only'
    nested.mkdir(parents=True); hidden.mkdir()
    for target in [album_folder / '01 Gentle chime.wav', album_folder / '02 Second chime.wav', nested / '01 Nested chime.wav', hidden / '01 Hidden chime.wav']:
        with wave.open(str(target), 'wb') as audio:
            audio.setparams((1, 2, 16000, 0, 'NONE', 'not compressed'))
            audio.writeframes(b''.join(struct.pack('<h', int(1200 * math.sin(2 * math.pi * 440 * i / 16000))) for i in range(16000)))
    (hidden / '.hidden').write_text('')
    (album_folder / 'cover.png').write_bytes(base64.b64decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jBz0AAAAASUVORK5CYII='))
    with sync_playwright() as p:
        browser = p.chromium.launch(headless=True, channel=os.environ.get('BOXIE_BROWSER_CHANNEL', 'msedge'))
        context = browser.new_context(viewport={'width':1280, 'height':900})
        page = context.new_page()
        errors = []; bad = []
        context.on('page', lambda new: new.on('pageerror', lambda error: errors.append(str(error))))
        page.on('pageerror', lambda error: errors.append(str(error)))
        page.on('response', lambda response: bad.append({'status':response.status,'path':response.url.split(origin)[-1]}) if response.status >= 500 else None)
        registered = False
        def go(path):
            response = page.goto(origin + path, wait_until='networkidle')
            assert response.status == 200, (path, response.status)
            expect(page.locator('#blazor-error-ui')).not_to_be_visible()
        def login():
            go('/Account/Login')
            page.locator('[name="Input.Email"]').fill(email)
            page.locator('[name="Input.Password"]').fill(password)
            page.get_by_role('button', name='Log in', exact=True).click()
            page.wait_for_url(lambda url: '/Account/Login' not in url)
        try:
            go('/Account/Register')
            page.locator('[name="Input.Name"]').fill('Parity browser family')
            page.locator('[name="Input.Email"]').fill(email)
            page.locator('[name="Input.Password"]').fill(password)
            page.locator('[name="Input.ConfirmPassword"]').fill(password)
            page.locator('button[type=submit]').click()
            page.wait_for_url('**/Account/RegisterConfirmation?**')
            page.get_by_role('link', name='Click here to confirm your account').click()
            registered = True
            login()
            print('PASS registration, confirmation, parent login', flush=True)
            for path in ['/', '/albums', '/library/add', '/library', '/library/upload', '/library/import/youtube', '/library/import/youtube/playlist', '/library/import/podcast', '/library/podcasts', '/tonies', '/tonies/accounts', '/tonies/uploads', '/family', '/family/manage', '/storage/settings']:
                go(path)
                assert '/Account/Login' not in page.url, path
            print('PASS all existing workflow routes and new empty states', flush=True)
            go('/albums/import')
            page.locator('#folder-files').set_input_files(str(album_folder))
            expect(page.get_by_role('button', name='Import folder', exact=True)).to_be_enabled()
            page.get_by_role('button', name='Import folder', exact=True).click()
            expect(page.get_by_text('Imported 4 tracks into 3 album folders.', exact=True)).to_be_visible(timeout=60000)
            page.get_by_role('link', name='Open imported albums').click()
            expect(page.get_by_role('heading', name='Story collection', exact=True)).to_be_visible()
            root_path = page.url.split(origin)[-1]
            expect(page.locator('.track-list li')).to_have_count(2)
            assert '01 Gentle chime' in page.locator('.track-list li').first.inner_text()
            cover = page.locator('.album-detail-heading img').get_attribute('src')
            assert page.request.get(origin + cover).status == 200
            track_url = page.locator('audio').first.get_attribute('src')
            assert page.request.get(origin + track_url, headers={'Range':'bytes=0-127'}).status == 206
            page.get_by_role('link', name='Browse nested albums').click()
            page.get_by_role('link', name='Nested adventures', exact=False).first.click()
            expect(page.get_by_role('heading', name='Nested adventures', exact=True)).to_be_visible()
            assert page.locator('.album-detail-heading img').get_attribute('src') == cover
            print('PASS folder import, ordered WAV audio, nested albums, inherited cover, audio range preview', flush=True)
            go(root_path + '/edit')
            page.locator('#album-price').fill('4')
            page.get_by_role('button', name='Move 02 Second chime up', exact=True).click()
            page.get_by_role('button', name='Save album', exact=True).click()
            page.wait_for_url(origin + root_path)
            assert '02 Second chime' in page.locator('.track-list li').first.inner_text()
            go(root_path + '/upload')
            expect(page.get_by_role('heading', name='No Tonies available', exact=True)).to_be_visible()
            print('PASS album editor reorder, shop price, unlinked upload empty state', flush=True)
            go('/family/manage')
            page.locator('#profile-name').fill('Sam')
            page.get_by_role('button', name='Save profile', exact=True).click()
            expect(page.get_by_text('Profile saved.', exact=True)).to_be_visible()
            page.get_by_role('switch').check()
            expect(page.locator('#award-profile')).to_be_visible()
            page.locator('#award-profile').select_option(label='Sam · 0 credits')
            page.locator('#award-amount').fill('5')
            page.locator('#award-reason').fill('Helping with the garden')
            page.get_by_role('button', name='Give credits', exact=True).click()
            expect(page.get_by_text('Credits awarded.', exact=True)).to_be_visible()
            page.locator('#voucher-amount').fill('3')
            page.get_by_role('button', name='Create voucher', exact=True).click()
            voucher = page.locator('.voucher-code strong').inner_text()
            parent_tab = context.new_page()
            parent_tab.goto(origin + '/family/manage', wait_until='networkidle')
            expect(parent_tab.get_by_role('button', name='Save profile', exact=True)).to_be_visible()
            old_cookie = context.cookies()
            go('/family')
            page.locator('form[action="/family/select"] button').first.click()
            page.wait_for_url(re.compile(r'/family/\d+$'))
            expect(page.get_by_role('heading', name='What shall we listen to?', exact=True)).to_be_visible()
            profile_path = page.url.split(origin)[-1]
            expect(page.get_by_role('heading', name='Parent only', exact=True)).to_have_count(0)
            expect(page.get_by_text('5 credits', exact=True)).to_be_visible()
            expect(parent_tab.get_by_role('button', name='Save profile', exact=True)).not_to_be_visible(timeout=10000)
            stale = browser.new_context()
            stale.add_cookies(old_cookie)
            stale_page = stale.new_page()
            stale_page.goto(origin + '/family/manage', wait_until='networkidle')
            assert '/Account/Login' in stale_page.url
            stale.close(); parent_tab.close()
            assert page.request.get(origin + track_url).status == 404
            print('PASS listener cookie, existing-parent-tab revocation, old-cookie rejection, hidden albums, audio access', flush=True)
            page.locator('#voucher-code').fill(voucher)
            page.get_by_role('button', name='Redeem', exact=True).click()
            expect(page.get_by_text('8 credits', exact=True)).to_be_visible()
            page.get_by_role('button', name='Unlock · 4 credits', exact=True).click()
            expect(page.get_by_text('4 credits', exact=True)).to_be_visible()
            assert page.request.get(origin + track_url).status == 200
            expect(page.get_by_role('button', name='Unlock · 4 credits', exact=True)).to_have_count(0)
            page.locator('#voucher-code').fill(voucher)
            page.get_by_role('button', name='Redeem', exact=True).click()
            expect(page.get_by_text('This voucher is unavailable or has already been used.', exact=True)).to_be_visible()
            go('/family/manage')
            assert '/Account/AccessDenied' in page.url or '/Account/Login' in page.url
            go(root_path + '/upload')
            expect(page.get_by_role('heading', name='No Tonies available', exact=True)).to_be_visible()
            print('PASS voucher single use, ledger, one-time purchase, parent-route denial, assigned-Tonie enforcement', flush=True)
            login()
            for width in [1280, 390]:
                page.set_viewport_size({'width':width, 'height':900})
                for path in ['/', '/albums', root_path, root_path+'/edit', '/library/add', '/tonies', '/family/manage']:
                    go(path)
                    assert page.evaluate('document.documentElement.scrollWidth <= innerWidth + 1'), (width,path,'horizontal overflow')
                page.screenshot(path=str(artifacts / ('family-' + str(width) + '.png')), full_page=True)
            assert not errors, errors
            assert not bad, bad
            print('PASS desktop/mobile layout, no JS errors or HTTP 5xx', flush=True)
        except Exception:
            page.screenshot(path=str(artifacts / 'failure.png'), full_page=True)
            (artifacts / 'failure.txt').write_text(page.locator('body').inner_text(), encoding='utf-8')
            raise
        finally:
            if registered:
                login()
                go('/Account/Manage/DeletePersonalData')
                inputs = page.locator('input[type=password]')
                if inputs.count(): inputs.fill(password)
                page.get_by_role('button', name='Delete data and close my account').click()
                page.wait_for_timeout(700)
                print('CLEANUP synthetic account deleted', flush=True)
            browser.close()
