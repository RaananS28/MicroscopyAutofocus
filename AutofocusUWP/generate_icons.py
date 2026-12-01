import math
import os
from PIL import Image, ImageDraw

def render_master_icon(size=2048):
    # Canvas for supersampling
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    # Scale factor
    scale = size / 2048.0
    
    # Center reference
    cx = 1000 * scale
    cy = 1080 * scale

    white = (240, 240, 240, 255)
    gray = (160, 160, 160, 255)
    dark_gray = (100, 100, 100, 255)
    green = (31, 175, 92, 255)       # Windows 10 Green Accent (#1FAF5C)

    # 1. Base
    b_pts = [
        (cx - 380 * scale, cy + 470 * scale),
        (cx + 380 * scale, cy + 470 * scale),
        (cx + 330 * scale, cy + 400 * scale),
        (cx - 330 * scale, cy + 400 * scale)
    ]
    draw.polygon(b_pts, fill=white)
    draw.rounded_rectangle([cx - 400 * scale, cy + 460 * scale, cx + 400 * scale, cy + 510 * scale], radius=int(16 * scale), fill=white)

    # 2. Main Curved Arm (C-shaped backbone)
    arm_points = [
        (cx - 280 * scale, cy + 410 * scale),
        (cx - 320 * scale, cy + 200 * scale),
        (cx - 320 * scale, cy - 100 * scale),
        (cx - 260 * scale, cy - 360 * scale),
        (cx - 100 * scale, cy - 540 * scale),
        (cx + 80 * scale, cy - 580 * scale),
        (cx + 140 * scale, cy - 550 * scale),
        (cx + 120 * scale, cy - 470 * scale),
        (cx + 30 * scale, cy - 470 * scale),
        (cx - 90 * scale, cy - 420 * scale),
        (cx - 180 * scale, cy - 260 * scale),
        (cx - 190 * scale, cy - 60 * scale),
        (cx - 180 * scale, cy + 180 * scale),
        (cx - 160 * scale, cy + 410 * scale)
    ]
    draw.polygon(arm_points, fill=white)

    # 3. Focus adjustment knobs on arm
    draw.ellipse([cx - 340 * scale, cy + 140 * scale, cx - 220 * scale, cy + 260 * scale], fill=gray)
    draw.ellipse([cx - 305 * scale, cy + 175 * scale, cx - 255 * scale, cy + 225 * scale], fill=white)

    # 4. Stage (specimen platform)
    stage_y = cy + 80 * scale
    draw.polygon([
        (cx - 160 * scale, stage_y),
        (cx + 360 * scale, stage_y),
        (cx + 340 * scale, stage_y + 45 * scale),
        (cx - 160 * scale, stage_y + 45 * scale)
    ], fill=white)

    # Specimen slide on stage
    draw.rectangle([cx + 20 * scale, stage_y - 12 * scale, cx + 220 * scale, stage_y], fill=gray)

    # Substage condenser
    draw.polygon([
        (cx + 70 * scale, stage_y + 50 * scale),
        (cx + 170 * scale, stage_y + 50 * scale),
        (cx + 150 * scale, stage_y + 130 * scale),
        (cx + 90 * scale, stage_y + 130 * scale)
    ], fill=gray)

    # 5. Head / Turret (Revolving nosepiece)
    head_x = cx + 120 * scale
    head_y = cy - 430 * scale
    draw.rectangle([head_x - 70 * scale, head_y - 80 * scale, head_x + 70 * scale, head_y + 40 * scale], fill=white)

    # Turret angle block
    draw.polygon([
        (head_x - 60 * scale, head_y + 40 * scale),
        (head_x + 60 * scale, head_y + 40 * scale),
        (head_x + 40 * scale, head_y + 110 * scale),
        (head_x - 40 * scale, head_y + 110 * scale)
    ], fill=white)

    # Active Objective Lens (pointing straight down to the slide)
    lens_x = head_x
    draw.polygon([
        (lens_x - 32 * scale, head_y + 110 * scale),
        (lens_x + 32 * scale, head_y + 110 * scale),
        (lens_x + 24 * scale, head_y + 240 * scale),
        (lens_x - 24 * scale, head_y + 240 * scale)
    ], fill=white)
    # Lens tip
    draw.polygon([
        (lens_x - 18 * scale, head_y + 240 * scale),
        (lens_x + 18 * scale, head_y + 240 * scale),
        (lens_x + 10 * scale, head_y + 275 * scale),
        (lens_x - 10 * scale, head_y + 275 * scale)
    ], fill=gray)

    # Inactive secondary objective lens (angled)
    draw.polygon([
        (head_x - 30 * scale, head_y + 80 * scale),
        (head_x - 10 * scale, head_y + 100 * scale),
        (head_x - 90 * scale, head_y + 200 * scale),
        (head_x - 110 * scale, head_y + 180 * scale)
    ], fill=gray)

    # 6. Eyepiece Tube & Ocular Lens (angled at 45° up and back)
    tube_start_x = head_x - 20 * scale
    tube_start_y = head_y - 80 * scale
    tube_end_x = tube_start_x - 220 * scale
    tube_end_y = tube_start_y - 220 * scale

    angle = math.radians(45)
    w = 36 * scale
    dx = w * math.sin(angle)
    dy = -w * math.cos(angle)

    draw.polygon([
        (tube_start_x - dx, tube_start_y - dy),
        (tube_start_x + dx, tube_start_y + dy),
        (tube_end_x + dx, tube_end_y + dy),
        (tube_end_x - dx, tube_end_y - dy)
    ], fill=white)

    # Eyepiece cylinder
    draw.polygon([
        (tube_end_x - dx * 1.3, tube_end_y - dy * 1.3),
        (tube_end_x + dx * 1.3, tube_end_y + dy * 1.3),
        (tube_end_x - 90 * scale + dx * 1.3, tube_end_y - 90 * scale + dy * 1.3),
        (tube_end_x - 90 * scale - dx * 1.3, tube_end_y - 90 * scale - dy * 1.3)
    ], fill=gray)
    # Eyepiece cap
    draw.polygon([
        (tube_end_x - 85 * scale - dx * 1.6, tube_end_y - 85 * scale - dy * 1.6),
        (tube_end_x - 85 * scale + dx * 1.6, tube_end_y - 85 * scale + dy * 1.6),
        (tube_end_x - 120 * scale + dx * 1.6, tube_end_y - 120 * scale + dy * 1.6),
        (tube_end_x - 120 * scale - dx * 1.6, tube_end_y - 120 * scale - dy * 1.6)
    ], fill=white)

    # 7. GREEN AUTOFOCUS TARGET (Centered exactly around the lens tip and specimen focal point!)
    target_cx = lens_x
    target_cy = head_y + 350 * scale   # Focal intersection

    # Focus ring (outer target circle)
    r_out = 220 * scale
    draw.ellipse([target_cx - r_out, target_cy - r_out, target_cx + r_out, target_cy + r_out], outline=green, width=int(26 * scale))

    # Inner reticle ring
    r_mid = 110 * scale
    draw.ellipse([target_cx - r_mid, target_cy - r_mid, target_cx + r_mid, target_cy + r_mid], outline=green, width=int(14 * scale))

    # 4 Crosshair Tick Marks
    tick_len = 80 * scale
    gap = 250 * scale
    thick = int(24 * scale)

    # Top tick
    draw.line([(target_cx, target_cy - gap), (target_cx, target_cy - gap - tick_len)], fill=green, width=thick)
    # Bottom tick
    draw.line([(target_cx, target_cy + gap), (target_cx, target_cy + gap + tick_len)], fill=green, width=thick)
    # Left tick
    draw.line([(target_cx - gap, target_cy), (target_cx - gap - tick_len, target_cy)], fill=green, width=thick)
    # Right tick
    draw.line([(target_cx + gap, target_cy), (target_cx + gap + tick_len, target_cy)], fill=green, width=thick)

    # 4 Corner Target Brackets (Camera autofocus bracket style)
    b_dist = 290 * scale
    b_len = 70 * scale
    b_thick = int(20 * scale)

    # Top-Left Bracket
    draw.line([(target_cx - b_dist, target_cy - b_dist), (target_cx - b_dist + b_len, target_cy - b_dist)], fill=green, width=b_thick)
    draw.line([(target_cx - b_dist, target_cy - b_dist), (target_cx - b_dist, target_cy - b_dist + b_len)], fill=green, width=b_thick)

    # Top-Right Bracket
    draw.line([(target_cx + b_dist, target_cy - b_dist), (target_cx + b_dist - b_len, target_cy - b_dist)], fill=green, width=b_thick)
    draw.line([(target_cx + b_dist, target_cy - b_dist), (target_cx + b_dist, target_cy - b_dist + b_len)], fill=green, width=b_thick)

    # Bottom-Left Bracket
    draw.line([(target_cx - b_dist, target_cy + b_dist), (target_cx - b_dist + b_len, target_cy + b_dist)], fill=green, width=b_thick)
    draw.line([(target_cx - b_dist, target_cy + b_dist), (target_cx - b_dist, target_cy + b_dist - b_len)], fill=green, width=b_thick)

    # Bottom-Right Bracket
    draw.line([(target_cx + b_dist, target_cy + b_dist), (target_cx + b_dist - b_len, target_cy + b_dist)], fill=green, width=b_thick)
    draw.line([(target_cx + b_dist, target_cy + b_dist), (target_cx + b_dist, target_cy + b_dist - b_len)], fill=green, width=b_thick)

    # Center focal dot
    draw.ellipse([target_cx - 20 * scale, target_cy - 20 * scale, target_cx + 20 * scale, target_cy + 20 * scale], fill=green)

    return img

def main():
    print("Rendering high-res master icon...")
    master = render_master_icon(2048)

    # Output directory
    assets_dirs = [
        r"c:\Users\Raanan\Documents\Coding\PCAP\Project\AutofocusUWP\Assets",
        r"c:\Users\Raanan\Documents\Coding\PCAP\Project\AutofocusUWP\bin\x64\Release\ilc\Assets",
        r"c:\Users\Raanan\Documents\Coding\PCAP\Project\AutofocusUWP\bin\x64\Debug\Assets"
    ]

    for d in assets_dirs:
        os.makedirs(d, exist_ok=True)

    # Required UWP asset resolutions:
    # 1. Square150x150Logo (300x300 for scale-200, 150x150 unscaled)
    # 2. Square44x44Logo (88x88 for scale-200, 44x44 unscaled, 24x24 targetsize-24)
    # 3. StoreLogo (50x50, 100x100)
    # 4. LockScreenLogo (48x48 for scale-200)
    # 5. Wide310x150Logo (620x300 for scale-200, 310x150 unscaled) - centered icon on transparent wide canvas
    # 6. SplashScreen (1240x600 for scale-200, 620x300 unscaled) - centered icon on #000000 canvas

    square_targets = {
        "Square150x150Logo.scale-200.png": (300, 300),
        "Square150x150Logo.png": (150, 150),
        "Square44x44Logo.scale-200.png": (88, 88),
        "Square44x44Logo.png": (44, 44),
        "Square44x44Logo.targetsize-24_altform-unplated.png": (24, 24),
        "Square44x44Logo.targetsize-24.png": (24, 24),
        "StoreLogo.png": (50, 50),
        "StoreLogo.scale-200.png": (100, 100),
        "LockScreenLogo.scale-200.png": (48, 48),
        "LockScreenLogo.png": (24, 24),
    }

    # Generate square icons
    for name, (w, h) in square_targets.items():
        resized = master.resize((w, h), Image.Resampling.LANCZOS)
        for d in assets_dirs:
            resized.save(os.path.join(d, name))
        print(f"Generated {name} ({w}x{h})")

    # Generate Wide310x150Logo (centered square icon in 2:1 aspect ratio)
    for name, (ww, wh) in [("Wide310x150Logo.scale-200.png", (620, 300)), ("Wide310x150Logo.png", (310, 150))]:
        wide_img = Image.new("RGBA", (ww, wh), (0, 0, 0, 0))
        icon_dim = int(wh * 0.85)
        icon_sq = master.resize((icon_dim, icon_dim), Image.Resampling.LANCZOS)
        ox = (ww - icon_dim) // 2
        oy = (wh - icon_dim) // 2
        wide_img.paste(icon_sq, (ox, oy), icon_sq)
        for d in assets_dirs:
            wide_img.save(os.path.join(d, name))
        print(f"Generated {name} ({ww}x{wh})")

    # Generate SplashScreen (icon centered on dark #000000 background)
    for name, (sw, sh) in [("SplashScreen.scale-200.png", (1240, 600)), ("SplashScreen.png", (620, 300))]:
        splash = Image.new("RGBA", (sw, sh), (0, 0, 0, 255))
        icon_dim = int(sh * 0.55)
        icon_sq = master.resize((icon_dim, icon_dim), Image.Resampling.LANCZOS)
        ox = (sw - icon_dim) // 2
        oy = (sh - icon_dim) // 2
        splash.paste(icon_sq, (ox, oy), icon_sq)
        for d in assets_dirs:
            splash.save(os.path.join(d, name))
        print(f"Generated {name} ({sw}x{sh})")

    # Save a preview for display
    preview = master.resize((512, 512), Image.Resampling.LANCZOS)
    preview.save(r"c:\Users\Raanan\Documents\Coding\PCAP\Project\AutofocusUWP\icon_preview.png")
    print("All assets successfully generated!")

if __name__ == "__main__":
    main()
