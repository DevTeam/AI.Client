export function position(image, x, y) {
    const bounds = image.getBoundingClientRect();
    return [(x - bounds.left) / bounds.width, (y - bounds.top) / bounds.height];
}
