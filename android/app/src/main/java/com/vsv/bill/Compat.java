package com.vsv.bill;

/**
 * Do this phone app and VSV Bill on the shop PC match? Both carry a number for the sync messages (/api/sync/).
 * Keep APP_PROTOCOL the same as PhoneServer.SyncProtocol on the PC, and add 1 to both when the messages change.
 * Raise MIN_PC when this app no longer works with an older PC.
 */
final class Compat {
    static final int APP_PROTOCOL = 2;
    static final int MIN_PC = 1;

    static final String OK = "";
    static final String UPDATE_APP = "app";
    static final String UPDATE_PC = "pc";

    private Compat() {
    }

    /**
     * @param pcProtocol the PC's own number (1 = a PC from before the version check, which sends none)
     * @param pcMinPhone the oldest phone app number the PC accepts
     */
    static String check(int pcProtocol, int pcMinPhone) {
        return check(pcProtocol, pcMinPhone, APP_PROTOCOL, MIN_PC);
    }

    static String check(int pcProtocol, int pcMinPhone, int app, int minPc) {
        if (app < pcMinPhone) return UPDATE_APP;
        if (pcProtocol < minPc) return UPDATE_PC;
        return OK;
    }

    static String message(String what) {
        if (UPDATE_APP.equals(what))
            return "Please update the app. This VSV Bill app is too old for the shop PC. Update it from Play Store.";
        if (UPDATE_PC.equals(what))
            return "Please update VSV Bill on the shop PC (icon: VSV Bill - Update & Run). It is too old for this app.";
        return "";
    }
}
