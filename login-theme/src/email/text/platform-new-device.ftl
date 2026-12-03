<#ftl output_format="plainText">
${noticeText}

<#list noticeDetails as line>
${line}
</#list>

<#if noticeLink??>${noticeLink}<#elseif noticeLinkHint??>${noticeLinkHint}</#if>

${noticeNotYou}
