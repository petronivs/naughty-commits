const scoreAnimations = new WeakMap();

export function revealVerdict(scoreElement, stampElement, score) {
    const previous = scoreAnimations.get(scoreElement);
    if (previous) cancelAnimationFrame(previous);
    if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    const start = performance.now();
    const duration = 800;
    function tick(now) {
        if (!scoreElement.isConnected) return;
        const progress = Math.min(1, (now - start) / duration);
        scoreElement.textContent = Math.round(score * (1 - Math.pow(1 - progress, 3))).toString();
        if (progress < 1) scoreAnimations.set(scoreElement, requestAnimationFrame(tick));
        else scoreAnimations.delete(scoreElement);
    }
    scoreAnimations.set(scoreElement, requestAnimationFrame(tick));
    if (typeof stampElement.animate === "function") {
        stampElement.animate([
            { opacity: 0, transform: "scale(1.12) rotate(-3deg)" },
            { opacity: 1, transform: "scale(1) rotate(-2deg)" }
        ], { duration: 350, delay: 650, fill: "backwards", easing: "cubic-bezier(.16,1,.3,1)" });
    }
}

export async function shareVerdict(title, text, url) {
    if (typeof navigator.share === "function") {
        try {
            await navigator.share({ title, text, url });
            return "shared";
        } catch (error) {
            if (error?.name === "AbortError") return "cancelled";
            throw new Error("Sharing failed. Nothing was copied.");
        }
    }
    if (!navigator.clipboard?.writeText) throw new Error("Clipboard is unavailable.");
    await navigator.clipboard.writeText(`${text}\n${url}`);
    return "copied";
}
