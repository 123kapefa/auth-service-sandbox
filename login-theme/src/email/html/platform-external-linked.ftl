<#ftl output_format="HTML">
<#-- Уведомление «к вашему аккаунту привязан внешний вход» (17.4), письмо из AccountNoticeResource: атрибуты noticeText и noticeNotYou. -->
<#import "template.ftl" as layout>
<@layout.emailLayout>
<@layout.title msg("platformExternalLinkedEmailTitle")/>
<@layout.paragraph noticeText/>
<@layout.note noticeNotYou/>
</@layout.emailLayout>
