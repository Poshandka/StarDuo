#!/usr/bin/env python3
"""Build the unchanged StarDuo UI sources with the PC host adapter."""
from pathlib import Path
import argparse
import os
import platform
import subprocess
import sys
import adapt_remote_ui
from adapt_remote_ui import replace_once

ROOT = Path(__file__).resolve().parent
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--device', action='store_true')
parser.add_argument('--mono-gc-trace', action='store_true', help='Link the Mono iOS host profiler hooks for isolated QA runs')
parser.add_argument('--dependencies', type=Path, required=True)
parser.add_argument('--ui-source', type=Path)
parser.add_argument('--output-root', type=Path)
args = parser.parse_args()
WORK = args.dependencies.resolve()
SOURCE = (args.ui_source or WORK/'ui').resolve()
device = args.device
sdk = 'iphoneos' if device else 'iphonesimulator'
arch = 'arm64' if device else platform.machine()
triple = arch + '-apple-ios18.0' + ('' if device else '-simulator')
out = (args.output_root or WORK/'NativeUI').resolve() / sdk
out.mkdir(parents=True, exist_ok=True)
generated = out / 'include'
generated.mkdir(exist_ok=True)
(generated / 'game_profile.h').write_text('#pragma once\n#include <stdint.h>\n#define DM_GAME_PAD_LAYOUT 0\n#define DM_GAME_PROGRAM_ID UINT64_C(0x5354445043434F52)\n')
sdk_path = subprocess.check_output(['xcrun', '--sdk', sdk, '--show-sdk-path'], text=True).strip()
includes = [generated, SOURCE / 'dm/host', SOURCE / 'dm/ios/Sources', ROOT / 'NativeUI', WORK / 'ANGLE-a92df08/include']
clang = ['xcrun', '--sdk', sdk, 'clang', '-target', triple, '-isysroot', sdk_path, '-fobjc-arc', '-fblocks', '-O2']
if device and args.mono_gc_trace:
    clang.append('-DSTARDUO_MONO_GC_TRACE=1')
for directory in includes: clang.extend(['-I', str(directory)])
objects = []
# The save format identity is independent of the app update version. A PC-only
# title key also keeps PC save trees separate from Switch-format cloud saves.
save_sync = (SOURCE/'dm/host/save_sync_apple.m').read_text()
anchor = '[NSBundle.mainBundle objectForInfoDictionaryKey:@"CFBundleShortVersionString"] ?: @"unknown"'
assert save_sync.count(anchor) == 1
save_copy = out/'SaveSync.m'
save_copy.write_text(save_sync.replace(anchor, '[NSBundle.mainBundle objectForInfoDictionaryKey:@"DMGameVersion"] ?: @"unknown"'))
pad_copy = out / 'DmGamepad.m'
pad_source = (SOURCE / 'dm/ios/Sources/DmGamepad.m').read_text()
pad_source = replace_once(pad_source, 'static void publish(void) {', '#include "ControllerMapping.inc"\nstatic void publish(void) {')
pad_source = replace_once(pad_source,
    '        static NSString *const names[B_N] = {@"A", @"B", @"X", @"Y", @"L3", @"R3", @"L", @"R", @"ZL", @"ZR", @"+", @"−"};\n', '')
pad_source = replace_once(pad_source, 'if (names[b]) _label[b] = label(_key[b], names[b]);',
    'NSString *legend=xboxGameLabels[xboxTargets[b]];\n            if (legend) _label[b] = label(_key[b], legend);')
pad_source = replace_once(pad_source, 'label(_rightKnob,@"R")', 'label(_rightKnob,xboxGameLabels[B_RS])')
pad_source = replace_once(pad_source, 'g_pixel_labels[@"R"]', 'g_pixel_labels[xboxGameLabels[B_RS]]')
pad_source = replace_once(pad_source,
    'if([@[@"A",@"B",@"X",@"Y",@"L",@"R",@"ZL",@"ZR",@"L3",@"R3",@"+",@"−"]containsObject:text]){g_pixel_labels[text]=(__bridge id)image;[g_view setNeedsLayout];}',
    '''for (int key = 0; key < B_N; key++) {
        if ([xboxGameLabels[key] isEqualToString:text]) {
            g_pixel_labels[text] = (__bridge id)image;
            [g_view setNeedsLayout];
            return;
        }
    }''')
# Reuse the four pixel-art tints in Xbox order at the physical east, south, north and west slots.
pad_source = replace_once(pad_source, '0xc9db8e,0xf6d49a,0xb8d6db,0xe8bba0', '0xe8bba0,0xc9db8e,0xf6d49a,0xb8d6db')
pad_source = replace_once(pad_source, 'pixel?MAX(12,18*u):_sideControls?MAX(9,18*u):18*u,pixel);',
    'MIN(rc.size.width*.26, pixel?MAX(12,18*u):_sideControls?MAX(9,18*u):18*u),pixel);')
touch_configuration = (SOURCE/'dm/ios/Sources/TouchControlsConfiguration.inc').read_text()
(out/'TouchControlsConfiguration.inc').write_text(replace_once(touch_configuration,
    '@"L",@"R",@"ABXY",@"D-pad",@"ZL / L",@"ZR / R",@"L3",@"R3",@"−",@"+",@"Screen controls"',
    '@"左摇杆",@"右摇杆",@"ABXY",@"方向键",@"LT / LB",@"RT / RB",@"LS",@"RS",@"View",@"Menu",@"屏幕按键"'))
pad_source = replace_once(pad_source,
    '''    if (tilted(g_pad_lx, g_pad_ly)) { lx = g_pad_lx; ly = g_pad_ly; }   // a tilted physical stick wins
    if (tilted(g_pad_rx, g_pad_ry)) { rx = g_pad_rx; ry = g_pad_ry; }
    const uint64_t manual=g_touch_btn|g_pad_btn;''',
    '''    int32_t plx=g_pad_lx,ply=g_pad_ly,prx=g_pad_rx,pry=g_pad_ry;
    uint64_t physical=mappedControllerLocked(&plx,&ply,&prx,&pry);
    if (tilted(plx,ply)) { lx=plx; ly=ply; }
    if (tilted(prx,pry)) { rx=prx; ry=pry; }
    const uint64_t manual=mapPadButtons(g_touch_btn,xboxTargets)|physical;''')
pad_source = replace_once(pad_source,'dm_companion_remote_input(g_touch_btn | g_pad_btn,','dm_companion_remote_input(manual,')
pad_source = replace_once(pad_source,'dm_input_set(g_touch_btn | g_pad_btn | g_shake_btn,','dm_input_set(manual | g_shake_btn,')
pad_source = replace_once(pad_source,'read_pad(GCExtendedGamepad *g)', 'read_pad(GCExtendedGamepad *g, BOOL connecting)')
pad_source = replace_once(pad_source,'read_pad(g);', 'read_pad(g, NO);')
pad_source = replace_once(pad_source,'read_pad(c.extendedGamepad);', 'read_pad(c.extendedGamepad, YES);')
pad_source = replace_once(pad_source,'g_pad_ry = axis(g.rightThumbstick.yAxis.value);',
    'g_pad_ry = axis(g.rightThumbstick.yAxis.value);\n    extern BOOL starduo_hardware_input_enabled(void);\n    if (connecting && !g_remote_phone && starduo_hardware_input_enabled()) suppressConnectedInputsLocked();')
pad_source = replace_once(pad_source, '#include "haptics_apple.h"', 'extern void starduo_select_controller(GCController *);')
pad_source = replace_once(pad_source, 'dm_haptics_apple_controller(0, g.controller)', 'starduo_select_controller(g.controller)')
pad_source = replace_once(pad_source, 'dm_haptics_apple_controller(0, nil)', 'starduo_select_controller(nil)')
pad_source = replace_once(pad_source, '    BOOL hide=any;', '    extern void starduo_pad_changed(BOOL);\n    BOOL hide=any;')
# The simulator can supply an MFi gamepad even in touch mode. Use the same
# simulator override for the remote layout and its advertisement as for the pad.
layout_controller = 'any' if device else 'hide'
pad_source = replace_once(pad_source, 'self->_padOff = hide; self->_controls.hidden = hide;',
    f'self->_starduoPhysicalHide = hide; self->_padOff = g_remote_phone ? {layout_controller} : (self->_sideControls && hide); self->_controls.hidden = self->_padOff; starduo_pad_changed({layout_controller});')
pad_source = replace_once(pad_source, '    BOOL _padOff;', '    BOOL _starduoPhysicalHide;\n    BOOL _padOff;')
pad_source = replace_once(pad_source, '_sideControls=dock;_suppressed=suppressed;', '''_sideControls=dock;_suppressed=suppressed;
    if(!g_remote_phone){_padOff=dock && _starduoPhysicalHide;_controls.hidden=_padOff;}''')
pad_source = replace_once(pad_source, '_fade.mode=MAX(0,MIN(2,mode));','_fade.mode=0;')
pad_source = replace_once(pad_source, 'dm_control_fade_hidden(&_fade,CACurrentMediaTime()) ? 0:0.65', '0.65')
pad_source = replace_once(pad_source, '    if(_fade.mode==2)return NO;', '''    if(_fade.mode==2)return NO;
    extern BOOL starduo_pointer_event(UIEvent *);
    if (!_previewMode && !g_remote_phone && _nativeSurface && starduo_pointer_event(event)) return NO;
    extern BOOL starduo_direct_menu_hit(UIView *, CGPoint);
    if(!_previewMode && !_sideControls && !g_remote_phone && _nativeSurface && starduo_direct_menu_hit(self,point))return NO;''')
pad_source = replace_once(pad_source, '- (void)updateArtwork {', '- (float)starduoControlsOpacity {return self.hidden||_controls.hidden ? 0 : _controls.opacity;}\n- (void)updateArtwork {')
pad_source=replace_once(pad_source,'- (CGPoint)stickHome {CGRect s=self.corner;', '''- (CGPoint)stickHome {
    if(!_sideControls && !g_remote_phone && front_controls_full_canvas() && self.bounds.size.width>self.bounds.size.height){
        CGRect safe=UIEdgeInsetsInsetRect(self.bounds,self.safeAreaInsets);
        CGFloat radius=[self stickR:0],r=radius+2;
        CGFloat leftGap=MIN(18,MAX(12,round(radius*.16)));
        CGPoint p=[self moved:CGPointMake(CGRectGetMinX(safe)+radius+leftGap,CGRectGetMaxY(safe)-r) group:@"leftStick" radius:r];
        p.x=MAX(CGRectGetMinX(safe)+r,MIN(CGRectGetMaxX(safe)-r,p.x));
        p.y=MAX(CGRectGetMinY(safe)+r,MIN(CGRectGetMaxY(safe)-r,p.y));
        return p;
    }
    CGRect s=self.corner;''')
pad_source=replace_once(pad_source,'    // Keep companion artwork inside the ring without shortening the HID throw.',
    '''    if(!i && !_sideControls && !g_remote_phone && front_controls_full_canvas() && self.bounds.size.width>self.bounds.size.height && r>0){
        CGFloat travel=MAX(0,r-K_KNOB_R*self.u)/r;
        return CGPointMake(p.x*travel,p.y*travel);
    }
    // Keep companion artwork inside the ring without shortening the HID throw.''')
pad_source = replace_once(pad_source, 'side(s,1,K_FACE_X*u,CGRectGetMaxY(s)-K_PAD_Y*u);return [self moved:p group:@"face" radius:self.faceGap+self.faceR];',
    '''side(s,1,K_FACE_X*u,CGRectGetMaxY(s)-K_PAD_Y*u);
    CGFloat edge=[self starduoHealthLeft];
    CGFloat maxX=edge-self.faceGap-self.faceR-4;
    if(edge>0)p.x=maxX;
    p=[self moved:p group:@"face" radius:self.faceGap+self.faceR];
    if(edge>0){
        p.x=MIN(p.x,maxX);
        p=starduo_hud_face_center(self,p,self.faceGap,self.faceR);
    }
    return p;''')
pad_source=replace_once(pad_source,'- (CGPoint)faceCenter {','''- (CGFloat)starduoHealthLeft {
    if(_sideControls || g_remote_phone || !front_controls_full_canvas() || self.bounds.size.width<=self.bounds.size.height)return 0;
    return starduo_hud_health_edge(self);
}
- (CGPoint)faceCenter {''')
pad_source=replace_once(pad_source,'- (CGFloat)faceDistance:(CGPoint)p {','''- (CGFloat)faceDistance:(CGPoint)p {
    CGFloat edge=[self starduoHealthLeft];if(edge>0 && p.x>=edge)return CGFLOAT_MAX;''')
pad_source=replace_once(pad_source,'- (uint64_t)faceAt:(CGPoint)p {','''- (uint64_t)faceAt:(CGPoint)p {
    CGFloat edge=[self starduoHealthLeft];if(edge>0 && p.x>=edge)return 0;''')
pad_source = replace_once(pad_source, '#include "companion_layout.h"', '#include "RemoteLayout.h"\n#import "HudControls.h"')
pad_source=replace_once(pad_source,
    'dm_companion_pad_primary_focus(dm_companion_pad_remote_phone(canvas.size,self.controlScale),self.controlScale,0)',
    'starduo_remote_phone_pad(canvas.size,self.controlScale,self.window.windowScene.interfaceOrientation==UIInterfaceOrientationLandscapeRight ? MAX(0,CGRectGetMaxX(self.bounds)-CGRectGetMaxX(canvas)-9):0)')
pad_source=replace_once(pad_source,'''    if(!_sideControls && front_controls_full_canvas() && (b==B_ZL || b==B_L)){
        // Stack the left shoulders in the lower rail, below the camera's
        // middle-height strip. The left stick and D-pad have a separate lane.
        p.y=CGRectGetMaxY(s)-(K_L_R*1.05+8)*u;
        if(z)p.y-=((K_L_R+K_ZL_R)*1.05+12)*u;
    }''','''    if(!_sideControls && !g_remote_phone && front_controls_full_canvas() && self.bounds.size.width>self.bounds.size.height){
        BOOL right=b==B_R || b==B_ZR;
        CGFloat edge=MAX(self.safeAreaInsets.left,self.safeAreaInsets.right);
        CGRect safe=UIEdgeInsetsInsetRect(self.bounds,UIEdgeInsetsMake(self.safeAreaInsets.top,edge,self.safeAreaInsets.bottom,edge));
        CGFloat radius=K_ZL_R*K_DROP_TIP*u,step=(K_ZL_R+K_L_R+15)*u;
        CGPoint outer=side(safe,right,K_ZL_X*u,CGRectGetMinY(safe)+K_ZL_Y*u);
        outer=[self moved:outer group:right?@"shoulderR":@"shoulderL" radius:radius];
        CGRect middle=CGRectInset(CGRectUnion([self pillRect:B_MINUS],[self pillRect:B_PLUS]),-8*u,-8*u);
        outer=starduo_hud_shoulder_anchor(outer,right,step,radius,safe,middle);
        if(!z)outer.x+=right?-step:step;
        return outer;
    }''')
pad_source+='''
CGSize starduo_remote_recess_size(UIView *view, BOOL face) {
    if(![view isKindOfClass:DmGamepad.class])return CGSizeZero;
    dm_companion_pad_layout pad=[(DmGamepad *)view sideGeometry];
    return face?dm_companion_pad_face_box(pad,pad.face_grab).size:CGSizeMake(pad.stick_r*2.2,pad.stick_r*2.2);
}
'''
pad_copy.write_text(pad_source)
# Both the host and the remote phone use the original controller driver. The
# PC input adapter applies launcher strength once, before routing a game event.
rumble = (SOURCE/'dm/host/haptics_apple.m').read_text()
begin = rumble.index('        const char *e = getenv("DM_RUMBLE_GAIN");')
end = rumble.index('#if TARGET_OS_IPHONE', begin)
rumble = rumble[:begin] + '        dm_haptics_init(apply, 1);\n' + rumble[end:]
rumble = replace_once(rumble, 'phoneSupported = CHHapticEngine.capabilitiesForHardware.supportsHaptics;', 'phoneSupported = NO;')
rumble = replace_once(rumble, '    self.failures = 0;', '    extern void starduo_rumble_engine_level(float);\n    starduo_rumble_engine_level(level.intensity);\n    self.failures = 0;')
rumble = replace_once(rumble, 'return [h createEngineWithLocality:GCHapticsLocalityDefault];', '''NSSet *locations = h.supportedLocalities;
        for (GCHapticsLocality location in @[GCHapticsLocalityDefault, GCHapticsLocalityHandles, GCHapticsLocalityAll, GCHapticsLocalityLeftHandle, GCHapticsLocalityRightHandle])
            if ([locations containsObject:location]) { CHHapticEngine *engine = [h createEngineWithLocality:location]; if (engine) return engine; }
        return nil;''')
rumble_copy = out/'ControllerHaptics.m'
rumble_copy.write_text(rumble)
for source in [pad_copy, rumble_copy, ROOT/'NativeUI/ControllerRumble.m', ROOT/'NativeUI/DeviceInput.m', ROOT / 'NativeUI/Bridge.m', ROOT/'NativeUI/ModPreview.m', ROOT/'NativeUI/RemoteCapture.m', ROOT/'NativeUI/LanTransport.m', ROOT/'NativeUI/PairingStore.m', ROOT / 'NativeUI/WorldTouch.m', ROOT / 'NativeUI/Angle.m', ROOT / 'NativeUI/FrameReadback.m', ROOT/'NativeUI/LauncherSupport.m', ROOT/'NativeUI/StartupTrace.m', ROOT/'NativeUI/ImportPicker.m', save_copy]:
    obj = out / (source.stem + '.o')
    subprocess.run([*clang, '-c', str(source), '-o', str(obj)], check=True)
    objects.append(obj)
remote = out/'RemoteSession.o'
subprocess.run([*clang, '-std=c++17', '-c', str(ROOT/'NativeUI/RemoteSession.mm'), '-o', str(remote)], check=True)
objects.append(remote)
for source in [WORK/'lz4/lz4.c',ROOT/'NativeUI/Lz4.c', SOURCE/'dm/host/hle_haptics.c']:
    obj=out/(source.parent.name+'_'+source.stem+'.o')
    subprocess.run(['xcrun','--sdk',sdk,'clang','-target',triple,'-isysroot',sdk_path,
        '-O3','-I',str(WORK/'lz4'),'-c',str(source),'-o',str(obj)],check=True)
    objects.append(obj)
swift = [SOURCE / 'dm/ios/Sources' / (name + '.swift') for name in
    ['StardewCompanion', 'StardewRemoteScreen', 'StardewWiki', 'StardewSessionStatus', 'StardewUpdates', 'TouchControls', 'GameHostingController',
     'LauncherSettings', 'CloudSaves', 'ControllerHapticsTest']]
touch_editor = SOURCE/'dm/ios/Sources/TouchControls.swift'
touch_editor_copy = out/touch_editor.name
touch_editor_copy.write_text(touch_editor.read_text().replace("companionText(", "settingsText("))
swift = [touch_editor_copy if source == touch_editor else source for source in swift]
launcher = (SOURCE/'dm/ios/Sources/Launcher.swift').read_text()
model_init = 'let model = LauncherModel(file.settings)'
if launcher.count(model_init) != 1:
    raise ValueError('Cannot locate the launcher settings model')
launcher = launcher.replace(model_init, '''let rows = UIDevice.current.userInterfaceIdiom == .pad ? file.settings :
        file.settings.filter { $0.env != "DM_POINTER_HIDE" && $0.env != "DM_SCROLL_GAIN" && $0.env != "DM_SCROLL_DIRECTION" }
    let model = LauncherModel(rows)
    if startLocalTitle(parent, model: model, done: done) { return true }''')
changes = {
    '"Set by an env file"': '"由配置文件指定"',
    '?? "Game")': '?? "Stardew")',
    'Text("Version ': 'Text("版本 ',
    'Button("Reset to tested defaults")': 'Button("恢复默认设置")',
    'Text("Brings back all settings this game was tested with.")': 'Text("恢复游戏语言、帧率显示和操作选项的默认值。")',
    'Text("Memory available")': 'Text("可用内存")',
    '                    }\n                }\n                .listStyle(.insetGrouped)':
        '                        PcBuildDetails()\n                    }\n                }\n                .listStyle(.insetGrouped)',
    'let h = GameHostingController(rootView: view)': 'let h = GameHostingController(rootView: view.environment(\\.locale, stardewSettingsLocale))',
    '''GeometryReader { geometry in
            HStack(spacing: 0) {
                ScrollView {
                VStack(spacing: 16) {''':
        '''PcLauncherLayout(settingsDisabled: startRequested) { compact in
                VStack(spacing: compact ? 8 : 16) {''',
    'Image(uiImage: icon).resizable().frame(width: 96, height: 96)':
        'Image(uiImage: icon).resizable().frame(width: compact ? 64 : 96, height: compact ? 64 : 96)',
    '''                .padding(16)
                .frame(maxWidth: .infinity, minHeight: geometry.size.height)
                }
                .frame(width: geometry.size.width / 3, height: geometry.size.height)
                List {''': '            } rows: {',
    '''                }
                .listStyle(.insetGrouped)
                .contentMargins(.horizontal, 12, for: .scrollContent)
                .frame(width: geometry.size.width * 2 / 3)
                .disabled(startRequested)
            }
        }''': '            }',
    '.fullScreenCover(isPresented:$showSecondScreen){StardewRemoteClient { showSecondScreen=false }}':
        '''.onChange(of: showSecondScreen, initial: true) { _, shown in
            if shown { PcRemoteDisplay.setCompanion(true) }
        }
        .fullScreenCover(isPresented: $showSecondScreen, onDismiss: { PcRemoteDisplay.setCompanion(false) }) {
            StardewRemoteClient { showSecondScreen = false }
        }''',
    '@State private var showSecondScreen=false':
        '@State private var showSecondScreen = pcUITestSavedHost != nil || pcRemoteTestEnvironment["STARDUO_UI_TEST_OPEN_COMPANION"] == "1"',
    'private struct SettingRow: View {': 'struct SettingRow: View {',
    '    @ObservedObject var m: LauncherModel\n\n    private var locked: Bool':
        '    @ObservedObject var m: LauncherModel\n    var launcherIcon: String? = nil\n\n    private var locked: Bool',
    '            Text(s.label)\n            if !note.isEmpty':
        '''            if let launcherIcon {
                // An automatic Label inside a form Picker can separate the icon and title.
                HStack(spacing: 10) {
                    Image(systemName: launcherIcon).foregroundStyle(.tint)
                        .frame(width: 28).accessibilityHidden(true)
                    Text(s.env == "DM_KITCHEN_STYLE" ? "厨房外观" : s.label)
                }
            } else { Text(s.label) }
            if !note.isEmpty && (launcherIcon == nil || locked)''',
    '                        }.disabled(startRequested)\n                        Button{showTouchControls':
        '                        }.disabled(startRequested).accessibilityIdentifier("launcher.saveCenter")\n                        Button{showTouchControls',
    'Button{showTouchControls=true}label:{Label(companionText("Touch controls"),systemImage:"gamecontroller")}':
        '''Button { showTouchControls = true } label: {
                            Label("按键设置", systemImage: "gamecontroller")
                        }.accessibilityIdentifier("launcher.inputSettings")''',
    '.sheet(isPresented:$showTouchControls){TouchControlsEditor()}':
        '.sheet(isPresented: $showTouchControls) { PcInputSettings() }',
    '.font(.title.weight(.bold)).multilineTextAlignment(.center)':
        '.font(.title.weight(.bold)).multilineTextAlignment(.center).lineLimit(1).minimumScaleFactor(0.6)',
    '.font(.callout).foregroundStyle(.secondary)\n                    playButton':
        '.font(.callout).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.6)\n                    playButton',
    '@State private var showResidents = false': '@State private var showResidents = false\n    @State private var showModLibrary = false\n    @State private var showFeedback = false',
    '    @State private var showCloudSaves = false': '''    @State private var showCloudSaves = false
    @State private var settingPage: PcSettingGroups.Page?
    @State private var startFromSteam = false''',
    '                        if isStardewCompanion() {': '''                        PcModRow { showModLibrary = true }
                        Button { showFeedback = true } label: {
                            Label("日志与反馈", systemImage: "doc.text.magnifyingglass")
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .contentShape(Rectangle())
                        }
                        .accessibilityIdentifier("launcher.feedback")
                        if isStardewCompanion() {''',
    '                    playButton\n                    startupStatus': '''                    playButton
                    if starduo_launcher_can_resume() {
                        Button("继续上次进度") { requestPlay(.latest) }
                            .buttonStyle(.bordered).disabled(startRequested)
                            .accessibilityIdentifier("launcher.resume.latest")
                    }
                    if starduo_launcher_can_restore_previous() {
                        Button("恢复上一份可用进度") { requestPlay(.previous) }
                            .buttonStyle(.bordered).disabled(startRequested)
                            .accessibilityIdentifier("launcher.resume.previous")
                    }
                    startupStatus''',
    '''    @ViewBuilder var playButton: some View {
        let button = Button(action: {
            guard !startRequested else { return }''': '''    private func requestPlay(_ destination: StarDuoLaunchDestination) {
            guard !startRequested else { return }
            starduo_launcher_play_pressed(destination)
            if sd_cloud_active() != 0 { cloud.playLocal(play); return }''',
    '''        }) { Text(dm_save_sync_text("Start now")).font(.title3.weight(.semibold)).frame(maxWidth: 220) }''': '''    }

    @ViewBuilder var playButton: some View {
        let button = Button(action: { requestPlay(.title) }) {
            Text(starduo_launcher_has_running_game() ? "返回游戏" : dm_save_sync_text("Start now"))
                .font(.title3.weight(.semibold)).frame(maxWidth: 220)
        }''',
    '        cloud.cancelPlay();startupChoice=nil;startRequested=false':
        '        starduo_launcher_play_cancelled()\n        cloud.cancelPlay();startupChoice=nil;startRequested=false',
    '''    var host: UIViewController?
    let view = LauncherView(m: model) {
        guard host != nil else { return }''':
        '''    weak var host: UIViewController?
    let view = LauncherView(m: model) { [weak parent] in
        guard let parent, let launchWindow = host?.viewIfLoaded?.window,
              launchWindow.rootViewController === parent else { return }''',
    '            done()\n        }':
        '            if launchWindow.rootViewController === parent { done() }\n        }',
    '        .sheet(isPresented: $showCloudSaves) { CloudSaves(model: cloud) }': '''        .sheet(isPresented: $showCloudSaves, onDismiss: {
            guard startFromSteam else { return }
            startFromSteam = false
            if sd_cloud_active() != 0 { requestPlay(.title) }
        }) {
            CloudSaves(model: cloud) {
                startFromSteam = true
                showCloudSaves = false
            }
        }
        .sheet(item: $settingPage) { PcSettingGroups.Details(page: $0, model: m) }''',
    '.sheet(isPresented:$showSecondScreenHost){StardewRemoteHost()}':
        '.sheet(isPresented:$showSecondScreenHost){StardewRemoteHost()}\n        .sheet(isPresented: $showModLibrary) { PcLauncherMods() }\n        .sheet(isPresented: $showFeedback) { PcLauncherMods(feedback: true) }\n        .onReceive(NotificationCenter.default.publisher(for: .init("StarDuoLauncherCloseMods"))) { _ in showModLibrary = false; showFeedback = false }',
}
for before, after in changes.items():
    assert launcher.count(before) == 1, before
    launcher = launcher.replace(before, after)
begin = launcher.index('                    ForEach(m.sections,')
end = launcher.index('                    Section {\n                        Button("恢复默认设置")', begin)
launcher = launcher[:begin] + '                    PcSettingGroups(model: m, page: $settingPage)\n' + launcher[end:]
begin = launcher.index('        .sheet(isPresented: $showResidents) {')
end = launcher.index('        .sheet(isPresented: $showCloudSaves,', begin)
launcher = launcher[:begin] + launcher[end:]
launcher = replace_once(launcher, '    @State private var showControllerTest = false\n', '')
# Keep the existing runtime preferences and diagnostics. Only remove the
# standalone performance sheet from the StarDuo launcher.
for line in (
    '    @State private var showPerformance=false',
    '                        Button{showPerformance=true}label:{Label(dm_save_sync_text("Performance settings"),systemImage:"waveform.path.ecg")}',
    '        .sheet(isPresented:$showPerformance){PerformanceSettings()}',
):
    launcher = replace_once(launcher, line + "\n", "")
# The standalone downloader arms this only after a verified foreground play request.
lab_view = launcher.index("private struct LauncherView: View")
idx = launcher.index(".preferredColorScheme(.dark)", lab_view)
launcher = launcher[:idx] + """.onAppear {
            DispatchQueue.main.async { tryPendingStart() }
        }
        .onReceive(NotificationCenter.default.publisher(for: UIApplication.didBecomeActiveNotification)) { _ in
            if pendingLocalPlay { DispatchQueue.main.async { tryPendingStart() } }
        }
        """ + launcher[idx:] + (ROOT/'Mobile/NativeStart.swift').read_text()
launcher = replace_once(launcher, '@_cdecl("dm_show_launcher")', '@MainActor @_cdecl("dm_show_launcher")')
launcher_copy = out/'Launcher.swift'
launcher_copy.write_text(launcher.replace("dm_save_sync_text(", "saveSettingsText(").replace("companionText(", "settingsText("))
save_center = SOURCE/'dm/ios/Sources/CloudSaves.swift'
save_text = save_center.read_text()
for before, after in {
    'dm_save_sync_text(key)': 'saveSettingsText(key)',
    '            .toolbar { ToolbarItem(placement: .confirmationAction) {\n                Button(cloudText("Done")) { model.cancelPlay(); dismiss() }.disabled(model.busy)':
        '''            .navigationBarTitleDisplayMode(.inline)
            .toolbar { ToolbarItem(placement: .cancellationAction) {
                Button { model.cancelPlay(); dismiss() } label: {
                    Label("设置", systemImage: "chevron.left").labelStyle(.titleAndIcon)
                }
                .accessibilityIdentifier("save-center.back")
                .disabled(model.busy)''',
    'DateFormatter.localizedString(from: $0, dateStyle: .short, timeStyle: .short)': 'settingsDate($0)',
    'DateFormatter.localizedString(from:date,dateStyle:.short,timeStyle:.short)': 'settingsDate(date)',
    '@Published var choosingFolder = false': '''@Published var choosingFolder = false
    @Published var farmPicker: FarmPickerRequest?
    var latestFarmPickerID: UUID?
    @Published var farmImportStatus = FarmImportStatus.idle''',
    'struct CloudSaves: View {\n    @ObservedObject var model: CloudSaveModel': '''struct CloudSaves: View {
    @ObservedObject var model: CloudSaveModel
    let playFromSteam: () -> Void
    @State private var showSteamCloud = false''',
    '                LocalSaveCenterSections(model:model)': '''                FarmImportSection(model: model, showSteamCloud: $showSteamCloud)
                LocalSaveCenterSections(model:model)''',
    '.onAppear{model.refreshCenter()}': '''.fullScreenCover(isPresented: $showSteamCloud, onDismiss: {
            if sd_cloud_active() != 0 { playFromSteam() }
            else if !model.busy { model.refreshCenter() }
        }) { PcSteamCloud().ignoresSafeArea(.container).interactiveDismissDisabled() }
        .onReceive(NotificationCenter.default.publisher(for: .init("StarDuoCloudClosed"))) { _ in
            showSteamCloud = false
        }
        .sheet(item: $model.farmPicker, onDismiss: model.farmPickerClosed) { request in
            FarmImportPicker { model.handleFarmSelection(request, urls: $0) }
                .presentationDetents([.large])
        }
        .onAppear{if model.farmPicker == nil && !model.busy && !showSteamCloud && sd_cloud_active() == 0 { model.refreshCenter() }}''',
    '.onDisappear { if !model.busy && !model.choosingFolder': '.onDisappear { if !showSteamCloud && !model.busy && model.farmPicker == nil && !model.choosingFolder',
}.items():
    save_text = replace_once(save_text, before, after)
save_center_copy = out/'CloudSaves.swift'
save_center_copy.write_text(save_text)
swift = [save_center_copy if source == save_center else source for source in swift]
swift += [launcher_copy, ROOT/'NativeUI/LauncherSupport.swift', ROOT/'NativeUI/FarmImport.swift', ROOT/'NativeUI/RemoteDisplay.swift',
          ROOT/'NativeUI/LauncherGroups.swift', ROOT/'NativeUI/InputSettings.swift', ROOT/'NativeUI/TouchLayoutForm.swift',
          ROOT/'NativeUI/ControllerMapping.swift', ROOT/'NativeUI/KeyboardMapping.swift']
remote_source=SOURCE/'dm/ios/Sources/StardewRemoteScreen.swift'
remote_text=adapt_remote_ui.remote_controller(remote_source.read_text())
remote_text=replace_once(remote_text, 'if status.text("role") != "client" { status.remote.browse(); status.refresh() }',
    'if status.text("role") != "client" { starduo_begin_companion_client(); status.refresh() }')
remote_text=replace_once(remote_text, '        .onChange(of: phase) { _, next in status.remote.active(next == .active) }',
    '''        .onChange(of: selected) { _, id in starduo_request_pairing_display(id) }
        .task(id: status.peers) {
            guard !status.paired, selected.isEmpty, let id = pcRemoteTestEnvironment["STARDUO_UI_TEST_PAIR_HOST"],
                  status.peers.contains(where: { $0["id"] == id && $0["saved"] != "1" }) else { return }
            selected = id
        }
        .task(id: selected) {
            guard !selected.isEmpty, selected == pcRemoteTestEnvironment["STARDUO_UI_TEST_PAIR_HOST"],
                  let pin = pcRemoteTestEnvironment["STARDUO_UI_TEST_PAIR_CODE"], pin.count == 6 else { return }
            do { try await Task.sleep(for: .seconds(12)) } catch { return }
            code = pin
            submitPairingCode()
        }
        .onChange(of: phase) { _, next in status.remote.active(next == .active) }''')
remote_text=replace_once(remote_text, '''                    codeFocused = false
                    status.remote.connect(selected, code: code)
                    status.refresh()''', '                    submitPairingCode()')
remote_text=replace_once(remote_text, '    private func leave() {', '''    private func submitPairingCode() {
        codeFocused = false
        status.remote.connect(selected, code: code)
        status.refresh()
    }
    private func leave() {''')
remote_text=remote_text.replace('On Mac or iPad, open iPhone second screen and start sharing.', 'iPad 打开游戏后可直接连接。首次连接请在 iPhone 输入 iPad 画面上的配对码。Mac 请先开启共享。')
remote_text=replace_once(remote_text, '            status.remote.active(true)', '''            status.remote.active(true)
            if let host = pcUITestSavedHost,
               status.peers.contains(where: { $0["id"] == host && $0["saved"] == "1" }) {
                status.remote.connect(host, code: "")
            }''')
remote_text+='''
// Repeat a paired-device capture using the regular saved-host connection.
let pcRemoteTestEnvironment: [String:String] = {
    let env = ProcessInfo.processInfo.environment
    return env["STARDUO_REMOTE_UI_TEST"] == "1" ? env : [:]
}()
var pcUITestSavedHost: String? {
    guard let raw = pcRemoteTestEnvironment["STARDUO_UI_TEST_SAVED_HOST"] else { return nil }
    return UUID(uuidString: raw)?.uuidString
}
'''
anchor='''        dm_gamepad_companion_frame(view, area)
    }'''
replacement='''        dm_gamepad_companion_frame(view, area)
        if ProcessInfo.processInfo.environment["STARDUO_REMOTE_UI_TEST"] == "1" {
            if view.viewWithTag(9401) == nil {
                let diagnostic = PcRemoteDiagnostic(frame: CGRect(x: 1, y: 1, width: 2, height: 2))
                diagnostic.tag = 9401; diagnostic.isAccessibilityElement = true
                diagnostic.pad = pad; diagnostic.owner = view
                diagnostic.accessibilityIdentifier = "StarDuoRemoteState"
                view.addSubview(diagnostic)
                if pcRemoteTestEnvironment["STARDUO_UI_TEST_CALENDAR"] == "1" {
                    starduo_capture_remote_calendar(pad, view)
                }
            }
        }
    }'''
assert remote_text.count(anchor)==1
remote_text=remote_text.replace(anchor,replacement)
remote_text+='''
private final class PcRemoteDiagnostic: UIView {
    weak var pad: UIView?
    weak var owner: UIView?
    override var accessibilityValue: String? {
        get {
            var value = DMCompanionRemote.shared().snapshot as? [String:Any] ?? [:]
            value["remoteSession"] = DMCompanionRemote.shared().status["session"]
            if let focus = pcRemoteMapFocus() { value["mapFocusX"] = focus.x; value["mapFocusY"] = focus.y }
            if let pad, let owner {
                for (key,item) in starduo_native_pad_geometry(pad,owner) as? [String:Any] ?? [:] {value[key]=item}
            }
            guard let data = try? JSONSerialization.data(withJSONObject: value), let text = String(data: data, encoding: .utf8) else { return nil }
            return text
        }
        set {}
    }
}
'''
remote_copy=out/'StardewRemoteScreen.swift';remote_copy.write_text(remote_text.replace("companionText(", "settingsText("))
swift=[remote_copy if source==remote_source else source for source in swift]
# The PC app has its own release number. Keep the original wiki's data-version
# check tied to the actual game version, without changing the frontend source.
wiki=SOURCE/'dm/ios/Sources/StardewWiki.swift'
original=wiki.read_text()
anchor='let version = bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? ""'
assert original.count(anchor)==1
patched=out/'StardewWiki.swift'
patched.write_text(original.replace(anchor,'let version = (bundle.object(forInfoDictionaryKey: "DMGameVersion") as? String) ?? (bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "")'))
swift=[patched if source==wiki else source for source in swift]
# Add phased room input in the generated adapter copy.
companion=SOURCE/'dm/ios/Sources/StardewCompanion.swift'
original=companion.read_text()
original=replace_once(original, 'for label in ["A", "B", "X", "Y", "L", "R", "ZL", "ZR", "L3", "R3", "+", "−"]',
    'for label in stardewPadLegends')
original=replace_once(original,'struct StardewMapPosition: Equatable {','''private struct SVTrackedVillager: Identifiable, Decodable, Equatable {
    let id, name, icon: String
    let x, y, w, h: Int
    let dim: Bool
}
struct StardewMapPosition: Equatable {''')
original=replace_once(original,'    @Published var mapFocus: CGPoint?', '''    @Published fileprivate var trackedVillagers: [SVTrackedVillager] = []
    private var trackedSource = ""
    @Published var mapFocus: CGPoint?''')
original=replace_once(original,'        if mapPosition != position { mapPosition = position }','''        let raw = ready && page == Self.mapPage ? text("map.tracked") : ""
        if raw != trackedSource {
            trackedSource = raw
            let markers = (try? JSONDecoder().decode([SVTrackedVillager].self, from: Data(raw.utf8))) ?? []
            if trackedVillagers != markers { trackedVillagers = markers }
        }
        for marker in trackedVillagers { requestImage(marker.icon) }
        if mapPosition != position { mapPosition = position }''')
original=replace_once(original,'                    if let player, model.panel.page == StardewDuoModel.mapPage, let face = model.panel.image {','''                    ForEach(model.trackedVillagers) { marker in
                        if let head = model.images[marker.icon] {
                            let extent = min(30, max(11, 12 * scale))
                            let factor = extent / CGFloat(max(1, max(marker.w, marker.h)))
                            Image(decorative: head, scale: 1).resizable().interpolation(.none)
                                .frame(width: CGFloat(marker.w) * factor, height: CGFloat(marker.h) * factor)
                                .brightness(marker.dim ? -0.22 : 0)
                                .position(x: x + CGFloat(marker.x) * scale / 4, y: y + CGFloat(marker.y) * scale / 4)
                                .accessibilityElement(children: .ignore).accessibilityLabel(marker.name)
                                .accessibilityIdentifier("stardew.map.npc." + marker.id)
                                .allowsHitTesting(false)
                        }
                    }
                    if let player, model.panel.page == StardewDuoModel.mapPage, let face = model.panel.image {''')
anchor='''        view.picture.event = { kind, point in
            guard kind != "cancel", model.number("room.selected") != 0 else { return }
            let tx = max(0, min(512, Int((x + point.x / frame.width * w) / 64)))
            let ty = max(0, min(512, Int((y + point.y / frame.height * h) / 64)))
            model.action(kind == "up" ? "furniture_place" : "furniture_preview", (ty << 16) | tx)
        }'''
replacement='''        let selection = UInt64(UInt32(truncatingIfNeeded: model.number("room.selection")))
        view.picture.event = { kind, point in
            if kind == "cancel" {
                model.action("furniture_touch_cancel", Int(truncatingIfNeeded: selection << 32)); return
            }
            guard model.number("room.selected") != 0 else { return }
            let tx = max(0, min(512, Int((x + point.x / frame.width * w) / 64)))
            let ty = max(0, min(512, Int((y + point.y / frame.height * h) / 64)))
            let token = Int(truncatingIfNeeded: (selection << 32) | UInt64((ty << 16) | tx))
            if kind == "down" { model.action("furniture_touch_begin", token) }
            model.action(kind == "up" ? "furniture_place" : "furniture_preview", token)
        }'''
assert original.count(anchor)==1
original=original.replace(anchor,replacement)
# Keep exact game-font geometry during async loading and list recycling. A
# system-font fallback changes intrinsic widths and makes ViewThatFits change
# sizes. Read metrics from the owner's installed font, without its GPU texture.
before='''        let glyphHeight = height * scale
        Group {
            if let image = model.images["text/" + value] {
                let aspect = CGFloat(image.width) / CGFloat(image.height)
                let fittedHeight = min(glyphHeight, (fitWidth ?? .infinity) / aspect)
                Image(decorative: image, scale: 1).resizable().interpolation(.none)
                    .frame(width: aspect * fittedHeight, height: fittedHeight)
            } else {
                Text(value).font(.system(size: glyphHeight * 0.66, weight: .medium, design: .monospaced))
                    .lineLimit(fitWidth == nil ? nil : 1).minimumScaleFactor(0.65).frame(maxWidth: fitWidth)
            }
        }.frame(height: glyphHeight).accessibilityElement(children: .ignore).accessibilityLabel(value).accessibilityHidden(false)
            .task(id: value) { model.requestText(value) }'''
after='''        let glyphHeight = height * scale
        let measured = SVBitmapTextMetrics.shared.measure(value)
        let controlWidth = model.number("font.control.\\(value).w"), controlHeight = model.number("font.control.\\(value).h")
        let metrics = controlWidth > 0 && controlHeight > 0 ? CGSize(width: controlWidth, height: controlHeight) : measured
        let aspect = metrics.width / metrics.height
        let fittedHeight = min(glyphHeight, (fitWidth ?? .infinity) / aspect)
        let bitmap = model.images["text/" + value].flatMap { $0.width > 1 && $0.height > 1 ? $0 : nil }
        let ready = bitmap != nil
        Group {
            if let image = bitmap {
                Image(decorative: image, scale: 1).resizable().interpolation(.none)
            } else {
                Text(verbatim: value).font(.system(size: fittedHeight * 0.72, weight: .medium))
                    .foregroundStyle(svInk).lineLimit(1).minimumScaleFactor(0.5)
            }
        }.frame(width: aspect * fittedHeight, height: fittedHeight).clipped()
            .frame(height: glyphHeight).accessibilityElement(children: .ignore).accessibilityLabel(value).accessibilityHidden(false)
            .accessibilityValue(SVBitmapTextMetrics.diagnostics ? "bitmap:\\(fittedHeight):\\(metrics.width)x\\(metrics.height):\\(ready ? 1 : 0)" : "")
            .transaction { $0.animation = nil }
            .task(id: value) { model.requestText(value) }'''
assert original.count(before)==1
original=original.replace(before,after)
before='''        Group {
            if let image = model.images[key] {
                Image(decorative: image, scale: 1).renderingMode(tint == nil ? .original : .template)
                    .resizable().interpolation(.none)
                    .frame(width: min(width, CGFloat(image.width) * scale), height: CGFloat(image.height) * scale)
            } else {
                Text(verbatim: text).font(.system(size: size * 0.72, weight: .medium))
                    .fixedSize(horizontal: false, vertical: true)
            }
        }.foregroundStyle(tint ?? svInk).frame(width: width, alignment: .leading)
            .accessibilityElement(children: .ignore).accessibilityLabel(text)
            .task(id: key) { model.requestBlockText(key) }'''
after='''        let metrics = SVBitmapTextMetrics.shared.measure(text, wrap: wrap)
        let bitmap = model.images[key].flatMap { $0.width > 1 && $0.height > 1 ? $0 : nil }
        let ready = bitmap != nil
        Group {
            if let image = bitmap {
                Image(decorative: image, scale: 1).renderingMode(tint == nil ? .original : .template)
                    .resizable().interpolation(.none)
            } else {
                Text(verbatim: text).font(.system(size: size * 0.72, weight: .medium))
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            }
        }.frame(width: min(width, metrics.width * scale), height: metrics.height * scale).clipped()
            .foregroundStyle(tint ?? svInk).frame(width: width, alignment: .leading)
            .accessibilityElement(children: .ignore).accessibilityLabel(text)
            .accessibilityValue(SVBitmapTextMetrics.diagnostics ? "bitmap:\\(metrics.height * scale):\\(metrics.width)x\\(metrics.height):\\(ready ? 1 : 0)" : "")
            .transaction { $0.animation = nil }
            .task(id: key) { model.requestBlockText(key) }'''
assert original.count(before)==1
original=original.replace(before,after)
before='''if blockImages.count > 12 { images.removeValue(forKey: blockImages.removeFirst()) }'''
after='''if blockImages.count > 48 { images.removeValue(forKey: blockImages.removeFirst()) }'''
assert original.count(before)==1
original=original.replace(before,after)
before='''                }.scrollBounceBehavior(.basedOnSize)
                    .padding(5).background(SVBox(model: model, edge: 7, fill: svTray))'''
after='''                }.scrollBounceBehavior(.basedOnSize)
                    .accessibilityIdentifier("StarDuoSocialList")
                    .padding(5).background(SVBox(model: model, edge: 7, fill: svTray))'''
assert original.count(before)==1
original=original.replace(before,after)
before='''if wantedText.count > 256 { images.removeValue(forKey: wantedText.removeFirst()) }'''
after='''if wantedText.count > 2048 { images.removeValue(forKey: wantedText.removeFirst()) }'''
assert original.count(before)==1
original=original.replace(before,after)
# Keep library controls inside the companion using the same game artwork.
anchor='''                    SVWorkbenchButton(model: model, title: "合作与存档", height: 48) {'''
replacement='''                    SVWorkbenchButton(model: model, title: "Mod 管理", height: 48) {
                        extrasOpen = false
                        modsOpen = true
                    }
'''+anchor
assert original.count(anchor)==1
original=original.replace(anchor,replacement)
for before,after in {
    '@State private var extrasOpen = false':'@State private var extrasOpen = false\n    @State private var modsOpen = false',
    '                    } else if sessionOpen {':'''                    } else if modsOpen {
                        SVModLibraryPage(model: model, surface: remoteMenu == nil ? 1 : 2) { modsOpen = false; extrasOpen = true }
                    } else if sessionOpen {''',
    'let selectedPage = sessionOpen || extrasOpen || wikiRequest != nil ? -1 : model.page':
        'let selectedPage = sessionOpen || extrasOpen || modsOpen || wikiRequest != nil ? -1 : model.page',
    'selected: wikiRequest != nil || extrasOpen || sessionOpen || [2, 6, 9].contains(selectedPage)':
        'selected: wikiRequest != nil || extrasOpen || sessionOpen || modsOpen || [2, 6, 9].contains(selectedPage)',
    '                sessionOpen = false\n                if extrasOpen':
        '                sessionOpen = false\n                modsOpen = false\n                if extrasOpen',
    '        extrasOpen = false\n        model.selectPage(page)':
        '        extrasOpen = false\n        modsOpen = false\n        model.selectPage(page)',
}.items():
    assert original.count(before)==1, before
    original=original.replace(before,after)
original+='\n'+(ROOT/'NativeUI/CompanionMods.swift.inc').read_text()
original+='\n'+(ROOT/'NativeUI/ModSettings.swift.inc').read_text()
original+='\n'+(ROOT/'NativeUI/BitmapText.swift.inc').read_text()
original=adapt_remote_ui.companion(original)
original=adapt_remote_ui.dialogue(original)
original+='\n'+(ROOT/'NativeUI/DialogueTouches.swift.inc').read_text()
original=replace_once(original, '                        case 3, 4, 7, 11: SVNotebookPanel(',
    '                        case 3 where remoteMenu != nil && PcRemoteDisplay.landscapePhone && geo.size.width > geo.size.height: SVPhoneCalendar(model: model)\n                        case 3, 4, 7, 11: SVNotebookPanel(')
original+='\n'+(ROOT/'NativeUI/PhoneCalendar.swift.inc').read_text()
original=replace_once(original, '.onChange(of: model.ready) { _, ready in if !ready { wikiRequest = nil } }',
    '''.onChange(of: model.ready, initial: true) { _, ready in
                if !ready { wikiRequest = nil }
                if ready, remoteMenu != nil, pcRemoteTestEnvironment["STARDUO_UI_TEST_CALENDAR"] == "1" { model.selectPage(3) }
                if ready, remoteMenu != nil, pcRemoteTestEnvironment["STARDUO_UI_TEST_MOD_DETAIL"] != nil { modsOpen = true }
            }''')
original+='\n'+(ROOT/'NativeUI/RemoteMenu.swift.inc').read_text()
before='''                    shortcut("检查更新") { updatesOpen = true }
                        .frame(width: min(200, surface.content.width), height: navHeight)
                        .background(SVBox(model: model, edge: 7))'''
after='''                    HStack(spacing: 6) {
                        shortcut("Mod 诊断") { modsOpen = true; extrasOpen = false; sessionOpen = false }
                            .background(SVBox(model: model, edge: 7))
                        shortcut("检查更新") { updatesOpen = true }
                            .background(SVBox(model: model, edge: 7))
                    }.frame(width: max(1, surface.content.width - 12), height: navHeight)'''
assert original.count(before)==1
original=original.replace(before,after)
for before,after in {
    '两端进入合作 / 本地交流':'标题页 → 合作 → 输入 IP',
    '合作 / 本地交流 / 主持':'标题页 → 合作 → 主持',
    '合作 / 本地交流 / 加入':'标题页 → 合作 → 输入 IP',
    '房主切后台会关闭房间':'房主请保持游戏运行',
    '切至后台后需重新加入':'连接中断后可重新加入',
}.items():
    assert original.count(before)==1
    original=original.replace(before,after)
patched=out/'StardewCompanion.swift';patched.write_text(original)
swift=[patched if source==companion else source for source in swift]
command = ['xcrun', '--sdk', sdk, 'swiftc', '-target', triple, '-sdk', sdk_path, '-O', '-swift-version', '5',
    '-module-name', 'StarDuoNativeUI', '-import-objc-header', str(ROOT / 'NativeUI/Bridge.h')]
if module_cache := os.environ.get('CLANG_MODULE_CACHE_PATH'):
    command.extend(['-module-cache-path', module_cache])
for directory in includes: command.extend(['-I', str(directory)])
subprocess.run([*command, '-emit-library', '-static', '-o', str(out / 'libStarDuoNativeUI.a'),
    *map(str, swift), str(ROOT / 'NativeUI/Support.swift'), *map(str, objects)], check=True)
print(out / 'libStarDuoNativeUI.a')
