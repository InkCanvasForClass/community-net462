"use strict";

const byId = id => document.getElementById(id);
const code = byId("code"), pages = byId("pages"), action = byId("action"), statusText = byId("status");
const messages = {
    cn: ["控制台配对码", "连接后，阅读视图和幻灯片放映都会触发联动。", "用选中页同步墨迹（实验性，可能与放映页不同）", "连接", "断开", "已配对，等待阅读或放映。", "正在联动。", "连接已关闭，请检查配对码和本机程序。", "无法读取 PowerPoint 视图。"],
    tw: ["主控台配對碼", "連線後，閱讀檢視和投影片放映都會觸發連動。", "用選取頁同步筆跡（實驗性，可能與放映頁不同）", "連線", "中斷連線", "已配對，等待閱讀或放映。", "連動中。", "連線已關閉，請檢查配對碼和本機程式。", "無法讀取 PowerPoint 檢視。"],
    en: ["Pairing code from the console", "Both Reading View and Slide Show activate linkage.", "Sync ink to the selected slide (experimental; may differ from the slide on screen)", "Connect", "Disconnect", "Paired. Waiting for Reading View or Slide Show.", "Linkage active.", "Disconnected. Check the code and local bridge.", "Cannot read the PowerPoint view."]
};

function officeCall(invoke) {
    return new Promise((resolve, reject) => invoke(result => {
        if (result.status === Office.AsyncResultStatus.Succeeded) resolve(result.value);
        else reject(result.error);
    }));
}

// Send a stable identifier without disclosing the local path or a cloud URL to ICC.
const unsavedId = crypto.randomUUID();
async function identity(url) {
    if (!url) return unsavedId;
    const bytes = await crypto.subtle.digest("SHA-256", new TextEncoder().encode(url));
    return Array.from(new Uint8Array(bytes), b => b.toString(16).padStart(2, "0")).join("");
}

async function handle(request) {
    const doc = Office.context.document;
    const view = await officeCall(done => doc.getActiveViewAsync(done));
    if (view !== Office.ActiveView.Read) return { ok: request.command === "status", isPresenting: false };
    const url = doc.url;
    const documentId = await identity(url);
    const reportTotal = Office.context.requirements.isSetSupported("PowerPointApi", "1.2");
    const canPage = typeof doc.goToByIdAsync === "function";
    if (request.command !== "status") {
        if (!canPage || documentId !== request.documentId) return { ok: false };
        let index;
        if (request.command === "next") index = Office.Index.Next;
        else if (request.command === "previous") index = Office.Index.Previous;
        else if (request.command === "goTo" && Number.isInteger(request.page) && request.page > 0) index = request.page;
        else return { ok: false };
        await officeCall(done => doc.goToByIdAsync(index, Office.GoToType.Index, done));
        return { ok: true };
    }

    const state = { ok: true, isPresenting: true, documentId, documentName: url?.split(/[?#]/)[0].split(/[\\/]/).pop(),
        reportPage: pages.checked, reportTotal, canPage, canJump: canPage };
    if (reportTotal) {
        state.totalPages = await PowerPoint.run(async context => {
            const count = context.presentation.slides.getCount();
            await context.sync();
            return count.value || null;
        }).catch(() => null);
    }
    if (state.reportPage) {
        const data = await officeCall(done => doc.getSelectedDataAsync(Office.CoercionType.SlideRange, done)).catch(() => null);
        const page = data?.slides?.length === 1 ? data.slides[0].index : null;
        if (Number.isInteger(page) && page > 0 && (!state.totalPages || page <= state.totalPages)) state.currentPage = page;
    }
    return state;
}

Office.onReady(info => {
    const language = Office.context.displayLanguage;
    document.documentElement.lang = language;
    const text = /^zh-(tw|hk|mo|hant|me)/i.test(language) ? messages.tw : /^zh/i.test(language) ? messages.cn : messages.en;
    [byId("prompt").textContent, byId("notice").textContent, byId("experimental").textContent, action.textContent] = text;
    if (info.host !== Office.HostType.PowerPoint || !Office.context.document.getActiveViewAsync) {
        statusText.textContent = text[8];
        return;
    }
    action.disabled = false;
    let socket;
    byId("pair").onsubmit = event => {
        event.preventDefault();
        if (socket) { socket.close(); return; }
        const ws = socket = new WebSocket(`wss://${location.host}/link`);
        code.disabled = pages.disabled = true;
        action.textContent = text[4];
        statusText.textContent = "…";
        ws.onopen = () => ws.send(code.value.trim().toUpperCase());
        ws.onmessage = async event => {
            const request = JSON.parse(event.data);
            const reply = await handle(request).catch(() => ({ ok: false }));
            if (ws.readyState !== WebSocket.OPEN) return;
            if (request.command === "status") {
                const message = !reply.ok ? text[8] : reply.isPresenting ? text[6] : text[5];
                if (message !== statusText.textContent) statusText.textContent = message;
            }
            ws.send(JSON.stringify(reply));
        };
        ws.onclose = () => {
            socket = null;
            code.disabled = pages.disabled = false;
            action.textContent = text[3];
            statusText.textContent = text[7];
        };
    };
});
