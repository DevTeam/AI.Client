package org.devteam.ai.ui;

import org.eclipse.swt.graphics.RGB;

/**
 * Which of the page's two themes the workbench is in.
 *
 * <p>The view stands on a background the workbench's theme paints, so that colour is the answer: a theme
 * is a light one when what is under the view is light. Reading the colour rather than the theme's id also
 * covers a theme this plugin has never heard of — another product's theme, a high-contrast one, a user's
 * own CSS.
 */
final class ChatTheme {

    static final String DARK = "dark";
    static final String LIGHT = "light";

    private ChatTheme() {
    }

    /**
     * The theme for a background colour: a light colour is a light theme.
     *
     * <p>The two Eclipse families are far apart — the light ones are near white and the dark ones near
     * black — so the threshold is not a matter of taste. The weights are the Rec. 709 luminance ones,
     * which keep a saturated colour from passing for a light one on its brightness alone.
     */
    static String of(RGB background) {
        if (background == null) return LIGHT;
        var luminance = 0.2126 * background.red + 0.7152 * background.green + 0.0722 * background.blue;
        return luminance < 128 ? DARK : LIGHT;
    }
}
