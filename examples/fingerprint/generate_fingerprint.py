# Synthetic fingerprint (no real person's biometrics): random noise grown into ridges by repeated oriented Gabor
# filtering along a loop-type orientation field (Sherlock-Monro: one core, one delta), then a finger-shaped mask,
# uneven pressure, sensor noise. args: outPath seed
import sys, math, cv2, numpy as np
out, seed = sys.argv[1], int(sys.argv[2])
rng = np.random.default_rng(seed)
H, W = 480, 400
y, x = np.mgrid[0:H, 0:W].astype(np.float64)
z = x + 1j * y
core, delta = complex(205, 190), complex(120, 360)
# Orientation of the ridges (radians, mod pi): half the angle difference to core and delta.
theta = 0.5 * (np.angle(z - core) - np.angle(z - delta))
# Far from the singular points the ridges become horizontal-ish arches at the bottom: blend towards 0.
far = np.clip((y - 400) / 80, 0, 1)
theta = np.angle((1 - far) * np.exp(2j * theta) + far * np.exp(0j)) / 2
period = 9.0
bank_n = 24
angles = np.arange(bank_n) * math.pi / bank_n
kernels = [cv2.getGaborKernel((21, 21), 3.5, a + math.pi / 2, period, 1.0, 0, ktype=cv2.CV_64F) for a in angles]
kernels = [k - k.mean() for k in kernels]
index = (np.round((theta % math.pi) / (math.pi / bank_n)).astype(int)) % bank_n
img = rng.standard_normal((H, W))
for it in range(30):
    resp = np.zeros_like(img)
    for i, k in enumerate(kernels):
        sel = index == i
        if sel.any():
            resp[sel] = cv2.filter2D(img, -1, k, borderType=cv2.BORDER_REFLECT)[sel]
    img = np.tanh(resp / (resp.std() + 1e-9) * 1.5)
ridges = (img + 1) / 2  # 1 = valley (bright), 0 = ridge (dark) after the sign choice below
# Finger shape: an ellipse with a soft edge, flatter at the bottom.
ell = ((x - 205) / 175) ** 2 + ((y - 230) / 225) ** 2
mask = np.clip((1.0 - ell) / 0.08, 0, 1)
pressure = cv2.GaussianBlur(rng.standard_normal((H, W)), (0, 0), 40)
pressure = 0.75 + 0.25 * pressure / (np.abs(pressure).max() + 1e-9)
contrast = mask * pressure
paper = 225
gray = paper - contrast * (1 - ridges) * 170
gray = cv2.GaussianBlur(gray, (0, 0), 0.8) + rng.normal(0, 6, (H, W))
cv2.imwrite(out, np.clip(gray, 0, 255).astype(np.uint8))
print("ok", out)
