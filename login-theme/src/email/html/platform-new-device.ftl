<#-- Уведомление о входе с нового устройства (17.2), письмо из AccountNoticeResource: атрибуты noticeText, noticeDetails (строки «Устройство», «Когда», «Сеть»), noticeLink и noticeLinkLabel (страница «Устройства» кабинета), noticeNotYou. -->
<#import "template.ftl" as layout>
<@layout.emailLayout>
<@layout.title msg("platformNewDeviceEmailTitle")/>
<@layout.paragraph noticeText/>
<#list noticeDetails as line>
<p style="margin:0 0 4px;font-size:13px;">${line}</p>
</#list>
<@layout.button noticeLink noticeLinkLabel/>
<@layout.note noticeNotYou/>
</@layout.emailLayout>
