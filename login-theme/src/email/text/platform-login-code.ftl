<#ftl output_format="plainText">
<#if linkCode!false>${msg("platformLinkCodeEmailText", realmName, linkProvider)}<#else>${msg("platformCodeEmailText", realmName)}</#if>

${code}

${msg("platformCodeEmailExpires", ttlMinutes)}
<#if linkCode!false>${msg("platformLinkCodeEmailIgnore")}<#else>${msg("platformCodeEmailIgnore")}</#if>
