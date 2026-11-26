package org.devteam.ai.ui;

import static org.junit.jupiter.api.Assertions.assertEquals;

import org.eclipse.swt.graphics.RGB;
import org.junit.jupiter.api.Test;

/**
 * Telling a light workbench from a dark one by the colour the view stands on: the Eclipse themes of both
 * families, a theme this plugin was never written for, and the saturated colours a user's own CSS theme
 * can produce.
 */
class ChatThemeTest {

    @Test
    void theLightWorkbenchThemesAreLight() {
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(new RGB(255, 255, 255)));
        // The default theme's list background and its shell.
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(new RGB(255, 255, 255)));
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(new RGB(240, 240, 240)));
    }

    @Test
    void theDarkWorkbenchThemesAreDark() {
        // Dark, Dark Modern and their list backgrounds.
        assertEquals(ChatTheme.DARK, ChatTheme.of(new RGB(46, 46, 46)));
        assertEquals(ChatTheme.DARK, ChatTheme.of(new RGB(30, 30, 30)));
        assertEquals(ChatTheme.DARK, ChatTheme.of(new RGB(37, 37, 37)));
        assertEquals(ChatTheme.DARK, ChatTheme.of(new RGB(0, 0, 0)));
    }

    @Test
    void aSaturatedColourIsJudgedByItsBrightnessAndNotItsLightestChannel() {
        // Pure blue has one channel at the top and is still a dark background; pure green is a light one.
        assertEquals(ChatTheme.DARK, ChatTheme.of(new RGB(0, 0, 255)));
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(new RGB(0, 255, 0)));
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(new RGB(255, 255, 0)));
    }

    @Test
    void aHighContrastBlackAndWhiteThemeStillReadsAsDarkAndLight() {
        assertEquals(ChatTheme.DARK, ChatTheme.of(new RGB(0, 0, 0)));
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(new RGB(255, 255, 255)));
    }

    @Test
    void aViewWithoutAColourOfItsOwnIsLight() {
        // Nothing painted: the page keeps the light set rather than guessing dark.
        assertEquals(ChatTheme.LIGHT, ChatTheme.of(null));
    }
}
