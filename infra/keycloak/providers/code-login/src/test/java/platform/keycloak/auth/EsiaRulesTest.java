package platform.keycloak.auth;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.Set;

import org.junit.jupiter.api.Test;
import org.junit.jupiter.params.ParameterizedTest;
import org.junit.jupiter.params.provider.ValueSource;

class EsiaRulesTest {

    @ParameterizedTest
    @ValueSource(strings = {"MYSYS01", "my-sys_1.0", "A"})
    void goodMnemonics(String value) {
        assertTrue(EsiaRules.mnemonic(value).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "  ", "with space", "кириллица", "a/b", "a;b", "<x>"})
    void badMnemonics(String value) {
        assertFalse(EsiaRules.mnemonic(value).ok());
    }

    @Test
    void mnemonicIsTrimmedAndBounded() {
        assertEquals("MYSYS", EsiaRules.mnemonic("  MYSYS ").value());
        assertTrue(EsiaRules.mnemonic("a".repeat(100)).ok());
        assertFalse(EsiaRules.mnemonic("a".repeat(101)).ok());
        assertFalse(EsiaRules.mnemonic(null).ok());
    }

    @Test
    void certificateHash_256_and_512_upperCased() {
        String h256 = "ab".repeat(32);
        String h512 = "cd".repeat(64);
        assertEquals(h256.toUpperCase(), EsiaRules.certificateHash(" " + h256 + " ").value());
        assertEquals(h512.toUpperCase(), EsiaRules.certificateHash(h512).value());
    }

    @ParameterizedTest
    @ValueSource(strings = {"", "abc", "zz", "ab", "xyz"})
    void badCertificateHash(String value) {
        assertFalse(EsiaRules.certificateHash(value).ok());
    }

    @Test
    void certificateHashOfWrongLength() {
        assertFalse(EsiaRules.certificateHash("ab".repeat(31)).ok());
        assertFalse(EsiaRules.certificateHash("ab".repeat(33)).ok());
        assertFalse(EsiaRules.certificateHash("ab".repeat(63)).ok());
    }

    @Test
    void environmentIsTestOrProd() {
        assertEquals("test", EsiaRules.environment(" TEST ").value());
        assertEquals("prod", EsiaRules.environment("prod").value());
        assertFalse(EsiaRules.environment("staging").ok());
        assertFalse(EsiaRules.environment(null).ok());
    }

    @Test
    void urlsByEnvironment() {
        EsiaRules.Urls test = EsiaRules.urls("test");
        assertEquals("https://esia-portal1.test.gosuslugi.ru/aas/oauth2/v2/ac", test.authorization());
        assertEquals("https://esia-portal1.test.gosuslugi.ru/aas/oauth2/v3/te", test.token());
        assertEquals("https://esia-portal1.test.gosuslugi.ru", test.api());
        EsiaRules.Urls prod = EsiaRules.urls("prod");
        assertEquals("https://esia.gosuslugi.ru/aas/oauth2/v2/ac", prod.authorization());
        assertEquals("https://esia.gosuslugi.ru", prod.api());
    }

    @ParameterizedTest
    @ValueSource(strings = {"1234567890abcdef", "p@ss-w0rd!#$%^&*()ab"})
    void goodSignerTokens(String value) {
        assertTrue(EsiaRules.signerToken(value).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {"short", "has space inside!!!", " leading123456789", "trailing123456789 ", "line\nbreak1234567890", "${vault.key}1234567", "кириллица12345678"})
    void badSignerTokens(String value) {
        assertFalse(EsiaRules.signerToken(value).ok());
    }

    @Test
    void signerTokenIsNeverTrimmed() {
        assertFalse(EsiaRules.signerToken("abcdefghabcdefgh\n").ok());
        assertEquals("abcdefghabcdefgh", EsiaRules.signerToken("abcdefghabcdefgh").value());
        assertTrue(EsiaRules.signerToken("a".repeat(500)).ok());
        assertFalse(EsiaRules.signerToken("a".repeat(501)).ok());
        assertFalse(EsiaRules.signerToken(null).ok());
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "https://signer.example.com/sign", "https://signer.example.com:8443/sign", "https://signer.example.com./sign",
        "http://10.0.0.5/sign", "http://192.168.1.10:9000/sign", "http://172.16.3.4/sign", "https://203.0.113.7/sign", "http://[fd00::1]/sign"})
    void goodSignerUrls(String url) {
        assertTrue(EsiaRules.signerUrl(url, Set.of()).ok(), url);
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "", "ftp://signer/sign", "signer/sign", "file:///etc/passwd", "gopher://signer", "https://user:pw@signer.example.com/sign", "https://signer.example.com/sign?a=1",
        "https://signer.example.com/sign#x", "https://signer.example.com:0/sign", "https://signer.example.com:70000/sign", "https://sign er.example.com/sign"})
    void malformedSignerUrls(String url) {
        assertFalse(EsiaRules.signerUrl(url, Set.of()).ok(), url);
    }

    @ParameterizedTest
    @ValueSource(strings = {
        "http://localhost/sign", "https://localhost/sign", "https://x.localhost/sign", "http://127.0.0.1/sign", "https://127.0.0.1/sign", "http://127.1.2.3/sign", "http://0.0.0.0/sign",
        "http://169.254.169.254/latest/meta-data", "https://169.254.169.254/", "http://[::1]/sign", "http://[fe80::1]/sign", "http://224.0.0.1/sign",
        "https://localhost./sign", "http://100.64.0.1/sign", "https://100.100.100.100/sign", "http://0.1.2.3/sign"})
    void serviceAddressesAreRejected(String url) {
        assertFalse(EsiaRules.signerUrl(url, Set.of()).ok(), url);
    }

    @Test
    void httpToSingleLabelNameNeedsTheOperatorAllowList() {
        // metadata, ip6-localhost, kubernetes, postgres… — имена без точки указывают на что угодно: сами по себе они не «внутренняя сеть».
        for (String name : new String[] {"metadata", "ip6-localhost", "ip6-loopback", "kubernetes", "postgres", "signer"}) {
            assertFalse(EsiaRules.signerUrl("http://" + name + ":8080/sign", Set.of()).ok(), name);
            assertFalse(EsiaRules.signerUrl("http://" + name + ":8080/sign", Set.of("other")).ok(), name);
        }
        assertTrue(EsiaRules.signerUrl("http://signer:8080/sign", Set.of("signer")).ok());
        assertTrue(EsiaRules.signerUrl("http://idp-stub:8190/sign", EsiaRules.allowedHosts("idp-stub, esia-signer-stub")).ok());
        assertTrue(EsiaRules.signerUrl("https://signer:8443/sign", Set.of()).ok());
    }

    @Test
    void resolvedNameMustNotPointAtServiceAddresses() throws Exception {
        java.util.function.Function<String, java.net.InetAddress[]> loopback = name -> {
            try {
                return new java.net.InetAddress[] {java.net.InetAddress.getByName("127.0.0.1")};
            } catch (java.net.UnknownHostException e) {
                throw new IllegalStateException(e);
            }
        };
        java.util.function.Function<String, java.net.InetAddress[]> metadata = name -> {
            try {
                return new java.net.InetAddress[] {java.net.InetAddress.getByName("203.0.113.9"), java.net.InetAddress.getByName("169.254.169.254")};
            } catch (java.net.UnknownHostException e) {
                throw new IllegalStateException(e);
            }
        };
        java.util.function.Function<String, java.net.InetAddress[]> publicOnly = name -> {
            try {
                return new java.net.InetAddress[] {java.net.InetAddress.getByName("203.0.113.9"), java.net.InetAddress.getByName("10.1.2.3")};
            } catch (java.net.UnknownHostException e) {
                throw new IllegalStateException(e);
            }
        };
        java.util.function.Function<String, java.net.InetAddress[]> unknown = name -> {
            throw new IllegalStateException("no such host");
        };
        assertFalse(EsiaRules.resolvedSafe("evil.example.com", loopback).ok());
        assertFalse(EsiaRules.resolvedSafe("evil.example.com", metadata).ok(), "любой служебный адрес среди ответов — отказ");
        assertTrue(EsiaRules.resolvedSafe("signer.example.com", publicOnly).ok());
        assertFalse(EsiaRules.resolvedSafe("nowhere.example.com", unknown).ok());
        assertTrue(EsiaRules.resolvedSafe("10.0.0.5", loopback).ok(), "литералы разбирает signerUrl, имя не разрешается");
    }

    @Test
    void publicHostOverPlainHttpIsRejected() {
        assertFalse(EsiaRules.signerUrl("http://signer.example.com/sign", Set.of()).ok());
        assertFalse(EsiaRules.signerUrl("http://203.0.113.7/sign", Set.of()).ok());
    }

    @Test
    void operatorAllowListNarrowsHosts() {
        Set<String> allowed = EsiaRules.allowedHosts(" signer.corp , Backup ");
        assertEquals(Set.of("signer.corp", "backup"), allowed);
        assertTrue(EsiaRules.signerUrl("https://signer.corp/sign", allowed).ok());
        assertTrue(EsiaRules.signerUrl("http://backup:8080/sign", allowed).ok());
        assertFalse(EsiaRules.signerUrl("https://other.example.com/sign", allowed).ok());
        assertTrue(EsiaRules.allowedHosts(null).isEmpty());
        assertTrue(EsiaRules.allowedHosts("  ").isEmpty());
    }

    @Test
    void signerUrlErrorNamesTheField() {
        assertEquals("signerUrl", EsiaRules.signerUrl("http://localhost/x", Set.of()).field());
        assertEquals("clientId", EsiaRules.mnemonic("!").field());
        assertEquals("certificateHash", EsiaRules.certificateHash("zz").field());
        assertEquals("signerToken", EsiaRules.signerToken("x").field());
    }
}
