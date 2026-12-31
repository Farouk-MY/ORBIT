import React from "react";
import ReactDOM from "react-dom/client";
import { CapsuleShellApp } from "./CapsuleShellApp";
import { MissionControlView } from "./MissionControlView";
import { SettingsView } from "./SettingsView";

const viewParam = new URLSearchParams(window.location.search).get("view");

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
