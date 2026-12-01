package org.devteam.ai.ui;

import org.eclipse.core.expressions.PropertyTester;
import org.eclipse.core.runtime.Platform;

public final class WorkmateToolbarTester extends PropertyTester {
    private static final String WORKMATE_TOOLBAR = "com.e1c.edt.ai.ui.chatView.ai";

    @Override
    public boolean test(Object receiver, String property, Object[] args, Object expectedValue) {
        for (var contribution : Platform.getExtensionRegistry().getConfigurationElementsFor("org.eclipse.ui.menus")) {
            if (!"menuContribution".equals(contribution.getName())) continue;
            for (var toolbar : contribution.getChildren("toolbar")) {
                if (WORKMATE_TOOLBAR.equals(toolbar.getAttribute("id"))) return true;
            }
        }
        return false;
    }
}
