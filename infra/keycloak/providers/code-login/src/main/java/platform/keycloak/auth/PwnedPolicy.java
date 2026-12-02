package platform.keycloak.auth;

import java.util.ArrayList;
import java.util.List;

/** Политика паролей realm как строка («length(8) and platformPwned(on)»): включена ли проверка по утечкам и как её включить или выключить. */
final class PwnedPolicy {

    static final String ID = "platformPwned";
    static final String ON = ID + "(on)";
    private static final String SEPARATOR = " and ";

    private PwnedPolicy() {
    }

    static boolean isOn(String policy) {
        return policy != null && entries(policy).stream().anyMatch(PwnedPolicy::isPwned);
    }

    /** Политика с проверкой по утечкам или без неё; остальные правила — как были, в том же порядке. */
    static String with(String policy, boolean enabled) {
        List<String> kept = new ArrayList<>();
        if (policy != null) {
            for (String entry : entries(policy)) {
                if (!isPwned(entry)) {
                    kept.add(entry);
                }
            }
        }
        if (enabled) {
            kept.add(ON);
        }
        return String.join(SEPARATOR, kept);
    }

    private static List<String> entries(String policy) {
        List<String> entries = new ArrayList<>();
        for (String entry : policy.split(" and ")) {
            String stripped = entry.strip();
            if (!stripped.isEmpty()) {
                entries.add(stripped);
            }
        }
        return entries;
    }

    private static boolean isPwned(String entry) {
        return entry.equals(ID) || entry.startsWith(ID + "(");
    }
}
