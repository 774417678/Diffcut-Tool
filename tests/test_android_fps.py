"""Static checks for the 0.4.15 game menu and optional FPS readout."""
from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[1]
JAVA = ROOT / 'android/app/src/main/java/io/diffcut/mobile'


class TestAndroidPlayerMenu(unittest.TestCase):
    def test_menu_has_exit_button_and_fps_toggle(self):
        player = (JAVA / 'PlayerActivity.java').read_text('utf-8')
        self.assertIn('dialog.button(controls,"退出游戏","请先在游戏中存档"', player)
        self.assertNotIn('dialog.link(controls,"返回游戏库"', player)
        self.assertIn('dialog.toggle(render,"显示帧率"', player)
        self.assertIn('setShowFps', player)
        self.assertIn('window.DiffcutFps', player)
        self.assertIn('FPS --', player)
        self.assertIn('%.1f FPS', player)
        self.assertIn('Gravity.TOP|Gravity.LEFT', player)

        dialog = (JAVA / 'PanelDialog.java').read_text('utf-8')
        self.assertIn('void button(LinearLayout list,String title,String hint,Runnable click)', dialog)
        self.assertIn('b.setBackground(feedback(c,ACCENT))', dialog)

        client = (JAVA / 'GameClient.java').read_text('utf-8')
        self.assertIn('fpsScript=asset(assets,"fps.js")', client)
        self.assertIn('injectFps(html)', client)
        asset = (ROOT / 'android/app/src/main/assets/fps.js').read_text('utf-8')
        self.assertIn('window.requestAnimationFrame', asset)
        self.assertIn('window.DiffcutFps', asset)
        self.assertIn('frame !== lastFrame', asset)


if __name__ == '__main__':
    unittest.main()
