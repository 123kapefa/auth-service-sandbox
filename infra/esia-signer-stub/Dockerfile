# Сервис подписи для стенда (песочница и CI): настоящая ГОСТ-подпись CMS для проверки подключения Госуслуг (ADR 0038). Не для боя: ключ одноразовый.
# BouncyCastle — та же версия, что внутри Keycloak 26.4.7; jar'ы сверяются по sha256 (цепочка поставки).
# Базовый образ — тегом (стенд, не бой); версия BouncyCastle закреплена sha256 ниже.
FROM eclipse-temurin:21-jdk
RUN set -eux; mkdir -p /opt/bc /app; cd /opt/bc; \
    for pair in \
      "bcprov-jdk18on 14cde2fdfaa8890480a8e5b67aceef0c90f96682c1e23c133bafdc9e0b3255ce" \
      "bcpkix-jdk18on bdc723e20834832ac6af136cb5b5ff05e43b71d4fa151cc6510d9212ee086e63" \
      "bcutil-jdk18on 4420691958ad1c0ba275a6d6d8a6317adbdbdc9277055b6a72aa89c88cda8c7d"; do \
      set -- $pair; \
      curl -fsSL -o "$1-1.82.jar" "https://repo1.maven.org/maven2/org/bouncycastle/$1/1.82/$1-1.82.jar"; \
      echo "$2  $1-1.82.jar" | sha256sum -c -; \
    done
COPY Signer.java /app/Signer.java
USER nobody
EXPOSE 8191
ENTRYPOINT ["java", "-cp", "/opt/bc/*", "/app/Signer.java"]
