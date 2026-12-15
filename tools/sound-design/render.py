"""Pisces • Rhine Lab. Original mechanical UI sounds. Python 3.10+ and NumPy.
Run in any directory. All timings are milliseconds from a specific UI event.
No extracted samples, MIDI, external plug-ins, or recorded speech are used.
"""
from pathlib import Path
from argparse import ArgumentParser
import csv
import wave
import zlib
import numpy as np

SR = 48000
pi = np.pi
def n(ms):
    return int(round(ms * SR / 1000))
def ramp(u):
    return .5 - .5 * np.cos(pi * np.clip(u, 0, 1))
def amp(db):
    return 10**(db / 20)
def rms(x):
    return np.sqrt(np.mean(x*x) + 1.e-18)
def db(a):
    return 20 * np.log10(a + 1.e-12)
def write(path, a, bits):
    limit = 1 << (bits - 1)
    assert np.isfinite(a).all() and np.max(np.abs(a)) < 1
    y = np.rint(a * (limit - 1)).astype('<i4')
    with wave.open(str(path), 'wb') as f:
        f.setparams((2, bits//8, SR, 0, 'NONE', 'not compressed'))
        f.writeframes(y.view('u1').reshape(-1, 4)[:, :bits//8].tobytes())

def clock(ms):
    return np.arange(n(ms)) * (1000 / SR)

def pan(v):
    # Keep speakers and mono playback consistent. No phase widening.
    a = (v + 1) * pi / 4
    return np.array([np.cos(a), np.sin(a)]).T * np.sqrt(2)

def noise(rng, count, freq, width=.68):
    # A broad log-frequency filter, driven by an independent friction surface.
    pad = 768
    size = count + 2 * pad
    f = np.maximum(1, np.fft.rfftfreq(size, 1/SR))
    curve = np.exp(-.5 * (np.log(f/freq)/width)**2) * np.sqrt(freq/f)
    curve *= 1/(1+(f/10300)**6)
    a = np.fft.irfft(np.fft.rfft(rng.normal(size=size)) * curve, n=size)[pad:-pad]
    return a/rms(a)

class Plate:
    def __init__(self, key, ms, level, caption):
        self.key, self.level, self.caption = key, level, caption
        self.x = np.zeros((n(ms), 2))
        self.r = np.random.default_rng(zlib.crc32(key.encode('ascii')))

    def add(self, t, y, gain, pos):
        start = max(0, n(t))
        stop = min(len(self.x), start+len(y))
        if stop <= start:
            return
        self.x[start:stop] += (y[:,None]*pan(pos))[:stop-start]*gain

    def contact(self, t, gain, hz, pos=0., life=5., hardness=.5):
        """A dry elastic impact. Size and hardness are independent of mass."""
        u = clock(life * 6 + 7)
        h = hardness
        # The modes lose pitch as the two surfaces separate. Cut them off
        # quickly, especially on the little high-frequency latch contacts.
        wave = np.zeros_like(u)
        for k, level, decay in ((1, .90, 1), (1.71, .48, .73), (2.97, .36, .46),
                                (4.16, .52*h, .25), (6.68, .32*h, .20)):
            f = hz * k * self.r.uniform(.968, 1.032)
            if f > 10800:
                continue
            phase = .002*pi*f*(u + .39*(1-np.exp(-u/.84)))
            wave += level*np.sin(phase + self.r.uniform(-.4, .4))*np.exp(-u/(life*decay))
        tap = noise(self.r, len(u), 2150+3100*h, .46)
        wave += (.09+.54*h)*tap*np.exp(-u/(1.4+h))
        self.add(t, wave*ramp(u/(.62-.5*h)), gain, pos)

    def pulse(self, t, gain, hz, ms, pos=0., bend=.6):
        """Short and round, with no tuned sustain or ringing release."""
        u = clock(ms)
        w = u / ms
        phase = .002*pi*hz*(u+bend*ms*.19*(1-np.exp(-w/.19)))
        tone = np.sin(phase) + .19*np.sin(2.02*phase+.2)*np.exp(-w*6)
        env = ramp(u/min(4., .12*ms))*np.exp(-w*4.5)*ramp((1-w)*3)
        self.add(t, tone*env, gain, pos)

    def sweep(self, t, gain, ms, start, end, pos0=0., pos1=0., peak=.5, width=.46):
        """Filtered air. Use a narrow band for a slide, wide for a release."""
        u = clock(ms)
        v = u/ms
        out = np.zeros(len(u))
        for j, freq in enumerate(np.geomspace(start, end, 6)):
            env = np.sin(np.maximum(0, 1-np.abs(v*5-j))*pi/2)
            out += env * noise(self.r, len(u), freq, width)
        env = ramp(v/peak)*ramp((1-v)/(1-peak))
        self.add(t, out*env, gain, pos0+(pos1-pos0)*ramp(v))

    def detents(self, t, gain, ms, count, hz, left, right, curve=1., grit=.06):
        """Individual escapement teeth, spaced to follow the visual wipe."""
        for i, z in enumerate(np.linspace(0, 1, count)):
            when = t + ms*z**curve + self.r.uniform(-grit, grit)*ms/count
            loc = left+(right-left)*z
            f = hz*self.r.uniform(.82, 1.2)*(1.15-.30*z)
            amp = (.52 + .48*np.sin(pi*z)) * (1 if i%3==0 else self.r.uniform(.48, .86))
            self.contact(when, gain*amp, f, loc, 1.65, .85)
            self.contact(when+2.7, gain*amp*.32, f*.51, loc, 1.3, .75)

    def data(self, t, gain, hz, pos=0., up=True, speed=1.):
        """Short scanning pulses, each with a small octave fold at its end."""
        for delay, ms, a, k in [(0, 8.6, 1, 1), (12, 4, .66, .77), (19.5, 11, .82, 1.47)]:
            v = clock(ms*speed)/(ms*speed)
            freq = hz*(k if up else 1.25/k)
            p = np.cumsum(2*pi/SR*freq*(1+(.33 if up else -.25)*v))
            x = np.sin(p+.57*np.sin(1.51*p)) + .26*np.sin(2.05*p)
            x += .14*noise(self.r, len(v), freq*2, .37)
            self.add(t+delay*speed, np.sin(pi*v)**1.5*x, gain*a, pos)

    def drift(self, t, gain, ms, low, high, pos0=0., pos1=0., peak=.5):
        """Soft moving refraction from a bank of loosely tracking modes.
        They emerge together without a distinct plucked or tonal attack."""
        v = clock(ms)/ms
        env = ramp(v/peak)*ramp((1-v)/(1-peak))
        position = pos0 + (pos1-pos0)*ramp(v)
        for i in range(14):
            start = low*self.r.lognormal(0, .21)
            end = high*self.r.lognormal(0, .12)
            freq = start+(end-start)*ramp(v)
            phase = self.r.uniform(-pi, pi) + np.cumsum(2*pi/SR*freq)
            part = np.sin(phase)*(.76+.24*np.sin(2*pi*v+self.r.uniform(0, 2*pi)))
            self.add(t, env*part, gain*.37, .83*position+(-1)**i*.16)

    def latch(self, t, gain, pos, scale=1.):
        """A miniature shutter: spring release, blade, lever hitting the stop."""
        for dt, g, hz, life, h in [(0, .65, 823, 3., .6), (3, .29, 3273, 2., .8),
                                    (9, .48, 1470, 2., .8), (17, .24, 3370, 1.3, .55),
                                    (26, .93, 478, 6., .37), (31, .47, 2093, 2., .86),
                                    (39, .29, 1130, 2.5, .42)]:
            self.contact(t+dt, gain*g, hz*scale, pos, life, h)
        self.sweep(t, gain*.37, 53, 3030*scale, 983*scale, pos-.08, pos+.08, .25)

    def leaf(self, t, gain, ms, left, right, scale=1., peak=.4):
        """A flexing sheet. Friction, fibre slip and the much lower flexural modes."""
        v = clock(ms)/ms
        loc = left+(right-left)*ramp(v)
        bend = ramp(v/peak)*ramp((1-v)/(1-peak))
        flutter = np.tanh(noise(self.r, len(v), 84, .64))
        # Stick-slip is sparse on entry, dense over the middle, dry on exit.
        clicks = np.zeros(len(v))
        ix = self.r.choice(len(v), size=n(ms)*3//100, replace=False)
        clicks[ix] = self.r.laplace(size=len(ix))*(.38+bend[ix])
        kernel = noise(self.r, n(4), scale*4140, .42)*np.exp(-clock(4)/.68)
        slips = np.convolve(clicks, kernel, mode='full')[:len(v)]
        edge = noise(self.r, len(v), 6200*scale, .34)
        mid = noise(self.r, len(v), 1930*scale, .46)
        friction = .55*slips/rms(slips)+.26*edge+.48*mid
        self.add(t, (1+.53*flutter)*friction*bend, gain, loc)
        # Paper buckles as the front edge crosses the new page.
        for k in range(3):
            u = np.clip(v-k*.038, 0, 1)
            e = np.exp(-.5*((u-peak)/(.064+.021*k))**2)
            f = (324+189*k)*scale*(1.64-.94*ramp(u))
            w = np.sin(np.cumsum(2*pi/SR*f*(1+.086*flutter))+k)
            body = noise(self.r, len(v), (380+280*k)*scale, .29)
            self.add(t, (w+.82*body)*bend*e, gain*(.79-.13*k), loc)

    def pressure(self, t, gain, ms, fundamental, apex):
        """A soft resonant air cavity under the identity. No pitched attack."""
        v = clock(ms)/ms
        env = ramp(v/apex) * ramp((1-v)/(1-apex))
        for side in [-1, 1]:
            flutter = noise(self.r, len(v), 11, .45)
            drift = 1 + .0017*flutter + side*.008*(1-ramp(v/apex))
            phase = np.cumsum(2*pi*fundamental/SR*drift)
            air = noise(self.r, len(v), fundamental*3, .33)
            y = (np.sin(phase) + .41*np.sin(phase*1.5+.27*side)
                 + .16*np.sin(phase*3.02+.3*side) + .23*air)
            self.add(t, y*env, .56*gain, side*.7)

    def bloom(self, t, gain, ms, freq, width=.28):
        """A stereo pressure halo with a mid channel that survives mono."""
        v = clock(ms)/ms
        e = ramp(v/.19)*ramp((1-v)/.81)
        mid = noise(self.r, len(v), freq, width)
        for side in [-.78, .78]:
            diffuse = noise(self.r, len(v), freq*1.7, width*1.28)
            self.add(t, e*(.46*mid+.64*diffuse), gain, side)

    def finish(self):
        a=self.x.copy()
        # Early reflections only: one small non-metallic enclosure shared by all cues.
        for ms,g,side in [(3.3,.072,False),(6.9,.048,True),(10.7,-.037,True),(16.6,.02,False)]:
            d=n(ms)
            a[d:] += g*(self.x[:-d,::-1] if side else self.x[:-d])
        f=np.maximum(np.fft.rfftfreq(len(a), 1/SR),1)
        eq=(1/(1+(41/f)**6)) / (1+(f/11700)**6)
        eq *= (1-.22*np.exp(-.5*(np.log(f/3380)/.39)**2))
        a = np.fft.irfft(np.fft.rfft(a,axis=0)*eq[:,None],axis=0,n=len(a))
        a[:n(.64)]*=ramp(clock(.64)/.64)[:,None]
        a[-n(10):]*=ramp(clock(10)/10)[::-1,None]
        # Match contact energy over a fixed 160 ms window (longer for the ident).
        # Never amplify a transient simply because it has a long quiet tail.
        # The low shoulder is only reached at contact transients.
        a=1.24*np.tanh(a/1.24)
        energy=np.sqrt(np.sum(a*a)/(2*max(n(160),len(a) if self.key=='boot' else 0)))
        a*=min(amp(self.level)/energy,amp(-6.5)/np.max(np.abs(a)))
        self.x=a
        return self

def ident():
    p = Plate('boot', 2630, -25., '开机 · 校准环、双鱼合拢、字标显影、工作台展开')
    # One beat is 400 ms. Match the 14 cells at 43 + 22*k in RhineBoot.Iris.
    # No motor bed: let the little impulses stand against negative space.
    p.pulse(8, .116, 158, 67, -.1)
    p.detents(37, .188, 286, 14, 2350, -.46, .45)
    p.sweep(21, .009, 360, 1860, 5800, -.6, .53, .37, .36)
    p.drift(35, .018, 385, 242, 177, -.44, .23, .33)
    p.bloom(79, .008, 404, 708, .28)
    p.contact(364, .121, 835, .36, 3.3, .71)
    p.contact(372, .056, 2320, .35, 2.1, .4)
    # Two lenses come into focus from opposite sides. Keep the approach light,
    # then a short breath of silence just before the mark becomes whole.
    p.latch(649, .089, -.43, 1.23)
    p.contact(693, .105, 1150, -.4, 3.6, .66)
    p.latch(718, .093, .42, .91)
    p.sweep(717, .015, 371, 620, 3820, -.58, .03, .76, .41)
    p.sweep(762, .014, 332, 880, 3200, .58, -.03, .72, .42)
    p.drift(815, .029, 265, 156, 203, -.38, 0, .66)
    p.drift(860, .011, 208, 706, 916, .4, 0, .62)
    # One felt-backed coupler, centred at 1.17 s on screen.
    p.pulse(1144, .192, 73, 392, 0, .58)
    p.contact(1147, .123, 359, 0, 9., .39)
    p.contact(1160, .087, 2045, .16, 2.45, .67)
    p.bloom(1143, .021, 445, 161, .25)
    p.drift(1148, .022, 311, 252, 213, .08, -.3, .13)
    p.sweep(1154, .012, 213, 1590, 450, .0, .11, .14)
    # Six distinct impressions under P I S C E S. No duplicate bass impact.
    for i, dt in enumerate([0, 56, 89, 119, 150, 202]):
        at = 1367+dt
        pan = -.28+.116*i
        p.contact(at, .116, 1210+61*i, pan, 2.9, .65)
        p.contact(at+10, .034, 2780, pan, 1.31, .79)
    p.leaf(1320, .010, 342, -.43, .46, 1.27)
    p.data(1595, .036, 2110, .23, True, .56)
    # Clear the room for the actual sheet of ground glass at 2020–2650 ms.
    # Slow high air and lower optical refraction travel at different rates.
    p.sweep(1960, .023, 635, 4220, 1570, -.74, .73, .5, .44)
    p.bloom(2010, .014, 582, 374, .56)
    p.drift(2030, .013, 486, 183, 253, -.55, .55, .38)
    p.sweep(2030, .007, 455, 4140, 6860, -.49, .47, .52, .31)
    p.detents(2058, .047, 321, 13, 3010, -.66, .62, 1.32)
    p.contact(2477, .087, 883, .4, 4.7, .31)
    p.pulse(2481, .044, 157, 110, .26, .41)
    p.pressure(63, .028, 573, 142, .34)
    p.pressure(862, .045, 965, 127, .39)
    p.pressure(1107, .018, 742, 253, .22)
    p.pressure(1915, .027, 692, 169, .55)
    return p


def controls():
    # Keep timing stable within each three-take family. Vary the material
    # and the way it moves, rather than pitch-shifting the whole sample.
    for i, f in enumerate([1., .91, 1.08]):
        s = str(i+1)
        p = Plate('nav'+s, 301, -30.1, '主栏目滑轨')
        p.contact(1, .118, 560*f, -.29, 3.3, .41)
        p.detents(9, .142, 118, [5, 8, 6][i], 1330*f, -.37, .23, [1.28, .83, 1.45][i])
        p.drift(0, .031, 181, 354*f, 249, -.27, .13, .34)
        p.sweep(5, .012, 140, 2650, 792, -.34, .19, .37)
        p.pulse(130, [.085, .099, .075][i], 133, 125, .19)
        p.contact(131, .12, 397*f, .26, 5.7, .44)
        yield p

        p = Plate('tab'+s, 98, -35., '分段页签')
        p.contact(0, .12, 1160*f, -.11, 3.25, .52)
        p.contact([15, 21, 10][i], [.075, .101, .05][i], 802*f, .11, 2.72, .43)
        p.sweep(2, .007, 56, 4800, 1990, -.12, .12, .3)
        yield p

        p = Plate('tap'+s, 85, -34., '轻按')
        p.contact(0, .132, 506*f, 0, [4.9, 6.1, 3.8][i], [.18, .11, .31][i])
        p.pulse(1, .066, 232*f, 42, 0, .8)
        yield p

        p = Plate('reveal'+s, 275, -31.2, '展开释义')
        p.data(0, [.032, .014, .04][i], 1610*f, -.09, True, [.64, .74, .54][i])
        p.contact(1, .084, 567*f, .04, 3.5, .21)
        p.drift(2, .021, 173, 385*f, 476*f, 0, .07, .26)
        p.pressure(1, .043, [213, 191, 230][i], 279*f, [.24, .14, .38][i])
        p.bloom(0, .012, 247, 1050*f, .28)
        p.sweep(8, .012, 189, 920, 3790*f, -.26, .24)
        yield p

        p = Plate('turn'+s, 237, -33.8, '下一张卡片')
        p.leaf(2, .072, [182, 150, 203][i], .37, -.28, f, [.46, .34, .52][i])
        if i == 1:
            p.leaf(51, .03, 134, .22, -.27, 1.23, .62)
        p.contact([112, 103, 122][i], .055, 293*f, -.17, 5., .2)
        p.sweep(56, .017, 144, 4480, 1710*f, .15, -.25, .36)
        yield p

    p = Plate('on', 138, -32.8, '开关接通')
    p.contact(0, .11, 488, -.18, 3., .32)
    p.contact(32, .19, 854, .12, 5.8, .69)
    p.contact(37, .094, 1950, .14, 2.11, .63)
    p.pulse(32, .081, 261, 54, .11)
    yield p
    p = Plate('off', 140, -32.4, '开关释放')
    p.contact(0, .166, 792, .19, 3.15, .36)
    p.contact(44, .19, 357, -.13, 4.68, .28)
    p.pulse(44, .086, 146, 74, -.11)
    yield p

    p = Plate('open', 246, -30.7, '打开面板')
    p.contact(2, .122, 473, -.1, 4.48, .37)
    p.pulse(0, .084, 176, 74, 0, .4)
    p.sweep(7, .027, 173, 689, 1850, -.18, .13, .45, .48)
    p.contact(128, .113, 847, .17, 3., .51)
    yield p
    p = Plate('close', 201, -30.7, '收起面板')
    p.sweep(0, .022, 96, 1140, 431, .17, 0, .27)
    p.contact(73, .12, 361, -.02, 5.8, .25)
    p.pulse(75, .115, 121, 107, 0, .6)
    yield p

    p = Plate('save', 248, -29., '保存设置或计划')
    p.detents(0, .112, 65, 4, 2280, -.13, .09, .79)
    p.contact(103, .16, 371, .05, 7., .46)
    p.contact(111, .042, 925, .01, 4.2, .74)
    p.pulse(104, .14, 125, 125, 0, .88)
    yield p
    p = Plate('pin', 162, -30.5, '收藏或置顶')
    p.latch(0, .087, .06, 1.31)
    p.contact(43, .117, 926, .1, 5.4, .72)
    p.contact(49, .087, 1680, .1, 3., .62)
    p.pulse(45, .085, 205, 53, .06)
    yield p
    p = Plate('unpin', 158, -32.5, '取消收藏或置顶')
    p.contact(0, .154, 787, .11, 3., .68)
    p.detents(5, .12, 52, 3, 1422, .12, -.13, .63)
    p.contact(79, .082, 410, -.13, 4.5, .18)
    yield p

    p = Plate('copy', 145, -34., '复制')
    for t, side in [(0, -.19), (54, .19)]:
        p.contact(t, .104, 1160, side, 3.1, .74)
        p.contact(t+4, .053, 2160, side, 1.96, .62)
    yield p
    p = Plate('paste', 183, -31., '粘贴')
    p.leaf(0, .029, 102, -.1, .1, 1.14, .26)
    p.contact(67, .149, 403, .06, 5.2, .37)
    p.pulse(70, .081, 179, 68)
    yield p
    p = Plate('swap', 225, -31., '交换语言')
    p.drift(0, .026, 99, 769, 523, .47, -.33, .33)
    p.contact(2, .124, 1450, .29, 3., .38)
    p.drift(58, .024, 119, 420, 662, -.47, .36, .54)
    p.contact(112, .091, 1100, -.29, 3., .34)
    p.sweep(10, .019, 121, 3980, 1123, .36, -.45)
    p.sweep(70, .014, 115, 1410, 3410, -.36, .39)
    yield p
    p = Plate('clear', 169, -33., '清空')
    p.leaf(0, .041, 119, .28, -.19, .79, .18)
    p.sweep(24, .037, 113, 2330, 412, .1, -.15, .34, .52)
    yield p

    # Packets leave as three short pulses. The reply settles in two lower,
    # rounder pulses. Do not echo the workbench's mechanical button sound.
    p = Plate('send', 221, -33.6, '提交翻译或追问')
    p.data(0, .069, 1650, -.18, True, .58)
    p.contact(1, .127, 876, -.12, 2.4, .73)
    p.detents(4, .068, 61, 4, 1380, -.09, .19, 1.47)
    p.data(62, .053, 1980, .18, True, .55)
    p.sweep(6, .015, 162, 1220, 3770, -.04, .34, .38, .35)
    yield p
    p = Plate('result', 267, -31.4, '译文或回复到达')
    p.pulse(2, .065, 483, 37, .14, .08)
    p.contact(1, .064, 1215, .14, 2.31, .65)
    p.pulse(71, .092, 321, 121, .02, .11)
    p.bloom(64, .009, 165, 945, .28)
    p.pressure(64, .024, 191, 320, .22)
    p.contact(72, .063, 1590, .02, 1.56, .4)
    p.latch(36, .054, .03, .97)
    yield p
    p = Plate('reject', 257, -28.5, '操作未完成')
    for t, f in [(0, 1), (112, .91)]:
        p.pulse(t, .133, 166*f, 94, 0, .42)
        p.contact(t, .124, 328*f, 0, 6., .27)
    yield p

    p = Plate('start', 469, -26.4, '进入学习')
    p.data(2, .064, 1430, -.26, False, 1.1)
    p.drift(1, .064, 263, 313, 152, -.16, 0, .5)
    p.sweep(0, .019, 227, 2383, 534, .22, .02, .67)
    p.bloom(55, .027, 409, 293, .39)
    p.pulse(166, .218, 94, 246, 0, .68)
    p.contact(170, .135, 391, 0, 6., .51)
    yield p
    p = Plate('back', 241, -31.5, '撤销或返回上一张')
    p.leaf(0, .048, 157, -.39, .26, .93, .66)
    p.contact(140, .089, 488, .21, 5., .28)
    p.contact(168, .051, 617, .24, 4., .38)
    yield p
    p = Plate('hint', 148, -33., '拼写提示')
    p.data(0, .078, 1760, 0, True, 1.3)
    p.sweep(16, .014, 100, 2340, 4270)
    yield p

    p = Plate('right', 223, -30.8, '答对 · 锁定')
    p.pulse(0, .147, 298, 58, -.12, .78)
    p.pulse(51, .125, 510, 90, .13, .12)
    p.contact(55, .092, 1610, .07, 2.1, .43)
    p.bloom(40, .016, 146, 1620)
    yield p
    p = Plate('wrong', 274, -30.1, '需订正 · 阻尼回弹')
    p.drift(0, .066, 139, 218, 159, 0, 0, .17)
    p.contact(1, .141, 336, 0, 5.1, .23)
    p.leaf(21, .016, 107, .12, -.19, .55, .25)
    p.pulse(134, .076, 141, 108, -.08, .42)
    yield p
    p = Plate('finish', 814, -25.4, '本轮完成 · 归档')
    p.leaf(0, .048, 133, -.42, .11, .86)
    p.leaf(69, .042, 155, -.33, .13, 1.03)
    p.detents(144, .079, 128, 7, 1827, -.14, .16, .8)
    p.pulse(282, .178, 94, 277, 0, .65)
    p.contact(278, .15, 481, 0, 7.5, .58)
    p.bloom(267, .029, 515, 318, .23)
    p.drift(293, .037, 360, 348, 421, .01, .13, .42)
    p.data(492, .029, 1710, .21, True, .8)
    p.pressure(266, .056, 523, 155, .28)
    yield p

def main():
    arg=ArgumentParser()
    arg.add_argument('--masters',type=Path,default=Path('Masters'))
    arg.add_argument('--runtime',type=Path,default=Path('InterfaceAudio'))
    arg.add_argument('--mix',type=Path,default=Path('Pisces-Sounds.wav'))
    cfg=arg.parse_args()
    cfg.masters.mkdir(parents=True, exist_ok=True)
    cfg.runtime.mkdir(parents=True, exist_ok=True)
    # A reference reel, with a separate slot for every individual take.
    mix=[]
    rows=[]
    for p in [ident(),*controls()]:
        p.finish()
        write(cfg.masters/(p.key+'.wav'),p.x,24)
        write(cfg.runtime/(p.key+'.wav'),p.x,16)
        slot = 3100 if p.key=='boot' else 900 if p.key=='finish' else 525
        rows.append((p.key,p.caption,len(p.x)//48,round(db(np.max(np.abs(p.x))),1),
                     round(db(rms(p.x)),1),round(sum(map(len,mix))/SR,3)))
        mix.extend([p.x,np.zeros((n(slot)-len(p.x),2))])
    cfg.mix.parent.mkdir(parents=True,exist_ok=True)
    write(cfg.mix,np.vstack(mix),24)
    with (cfg.masters.parent/'index.csv').open('w',newline='',encoding='utf-8-sig') as f:
        table=csv.writer(f)
        table.writerow(('ID','交互','长度 ms','峰值 dBFS','RMS dBFS','试听位置 s'))
        table.writerows(rows)
    print(len(rows),'files; runtime bytes',sum(f.stat().st_size for f in cfg.runtime.glob('*.wav')))

if __name__=='__main__':
    main()
