<#-- Код входа из плагина code-login (EmailCodeSender): атрибуты code, ttlMinutes и linkCode (код подтверждения привязки внешнего входа, 17.4; linkProvider — имя сервиса, который привязывают). -->
<#import "template.ftl" as layout>
<@layout.emailLayout>
<#if linkCode!false>
<@layout.title msg("platformLinkCodeEmailTitle")/>
<@layout.paragraph msg("platformLinkCodeEmailText", realmName, linkProvider)/>
<#else>
<@layout.title msg("platformCodeEmailTitle")/>
<@layout.paragraph msg("platformCodeEmailText", realmName)/>
</#if>
<p style="margin:16px 0;padding:12px 16px;border:1px solid #d0d0d0;border-left:4px solid #3c3c3c;background:#f7f7f7;text-align:center;font-family:${layout.mono};font-size:28px;font-weight:600;letter-spacing:0.3em;color:#2e2e2e;">${code}</p>
<@layout.note msg("platformCodeEmailExpires", ttlMinutes)/>
<#if linkCode!false>
<@layout.note msg("platformLinkCodeEmailIgnore")/>
<#else>
<@layout.note msg("platformCodeEmailIgnore")/>
</#if>
</@layout.emailLayout>
