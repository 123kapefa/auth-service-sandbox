<#ftl output_format="HTML">
<#-- Уведомление о входе с нового устройства (17.2), письмо из AccountNoticeResource: атрибуты noticeText, noticeDetails (строки «Устройство», «Когда», «Сеть»), noticeNotYou и либо noticeLink с noticeLinkLabel (страница «Устройства» кабинета), либо noticeLinkHint (адрес кабинета надёжно не известен — кнопки нет). Автоэкранирование HTML включено: подстановки не раскрываются как разметка. -->
<#import "template.ftl" as layout>
<@layout.emailLayout>
<@layout.title msg("platformNewDeviceEmailTitle")/>
<@layout.paragraph noticeText/>
<#list noticeDetails as line>
<p style="margin:0 0 4px;font-size:13px;">${line}</p>
</#list>
<#if noticeLink??>
<@layout.button noticeLink noticeLinkLabel/>
<#elseif noticeLinkHint??>
<p style="margin:12px 0 0;font-size:13px;">${noticeLinkHint}</p>
</#if>
<@layout.note noticeNotYou/>
</@layout.emailLayout>
