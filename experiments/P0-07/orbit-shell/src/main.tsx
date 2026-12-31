import React from "react";
import ReactDOM from "react-dom/client";
import { CapsuleShellApp } from "./CapsuleShellApp";
import { MissionControlView } from "./MissionControlView";
import { SettingsView } from "./SettingsView";

const hashView = window.location.hash.replace(/^#/, "");
const queryView = new URLSearchParams(window.location.search).get("view");
const viewParam = hashView || queryView;

function RootRouter() {
  if (viewParam === "mission-control") {
    return <MissionControlView />;
  }
  if (viewParam === "settings") {
    return <SettingsView />;
  }
  return <CapsuleShellApp />;
}

ReactDOM.createRoot(document.getElementById("root") as HTMLElement).render(
  <React.StrictMode>
    <RootRouter />
  </React.StrictMode>,
);
