import numpy as np

def full_energy(image):
    a = np.pad(image.astype(np.int64), 1, mode="edge")
    gx = (-a[:-2, :-2] + a[:-2, 2:]
          - 2*a[1:-1, :-2] + 2*a[1:-1, 2:]
          - a[2:, :-2] + a[2:, 2:])
    gy = (-a[:-2, :-2] - 2*a[:-2, 1:-1] - a[:-2, 2:]
          + a[2:, :-2] + 2*a[2:, 1:-1] + a[2:, 2:])
    return gx*gx + gy*gy
