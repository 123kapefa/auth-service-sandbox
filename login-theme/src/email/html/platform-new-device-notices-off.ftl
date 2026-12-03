<#ftl output_format="HTML">
<#-- Уведомление «вы выключили уведомления о входах с новых устройств» (17.2), письмо из AccountNoticeResource: атрибуты noticeText и noticeNotYou. -->
<#import "template.ftl" as layout>
<@layout.emailLayout>
<@layout.title msg("platformNewDeviceNoticesOffEmailTitle")/>
<@layout.paragraph noticeText/>
<@layout.note noticeNotYou/>
</@layout.emailLayout>
